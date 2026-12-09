using System;
using System.Collections.Generic;

namespace NonsensicalKit.Core.Editor
{
    public enum NonsensicalPackageImportPhase
    {
        Idle = 0,
        WaitingToStart = 1,
        Adding = 2,
        Completed = 3,
        Aborted = 4
    }

    public enum NonsensicalPackageImportCommand
    {
        Wait = 0,
        StartAdd = 1
    }

    public struct NonsensicalPackageImportTickContext
    {
        public bool EditorIdle;
        public bool RequestInFlight;
        public bool RequestCompleted;
        public bool RequestSucceeded;
        public double ElapsedSeconds;
        public int FramesInPhase;
        public double SecondsInPhase;
        public bool CancelRequested;
        public bool CurrentUrlMissing;
        public bool CurrentAlreadyEmbedded;
        public bool RequestSkip;
    }

    [Serializable]
    public sealed class NonsensicalPackageImportSnapshot
    {
        public int Host;
        public int Phase;
        public int CurrentIndex = -1;
        public int[] Pending = Array.Empty<int>();
        public int[] Succeeded = Array.Empty<int>();
        public int[] Failed = Array.Empty<int>();
        public int[] Skipped = Array.Empty<int>();
        public int[] Unattempted = Array.Empty<int>();
        public int Total;
        public int StartAddRejects;
        public string AbortReason = string.Empty;
    }

    /// <summary>
    /// 包导入状态机：失败后冷却再继续；超时/取消/UPM 拒绝对不立刻发下一个 Client.Add。
    /// </summary>
    public sealed class NonsensicalPackageImportMachine
    {
        public const int MinCooldownFrames = 5;
        public const double RequestTimeoutSeconds = 480d;
        public const double IdleWaitTimeoutSeconds = 180d;
        public const int MaxStartAddRejects = 8;

        private readonly List<int> _pending = new List<int>();
        private readonly List<int> _succeeded = new List<int>();
        private readonly List<int> _failed = new List<int>();
        private readonly List<int> _skipped = new List<int>();
        private readonly List<int> _unattempted = new List<int>();
        private int _currentIndex = -1;
        private int _startAddRejects;

        private NonsensicalPackageImportMachine()
        {
        }

        public NonsensicalKitPackageHost Host { get; private set; }
        public NonsensicalPackageImportPhase Phase { get; private set; }
        public int Total { get; private set; }
        public int CurrentIndex => _currentIndex;
        public IReadOnlyList<int> Pending => _pending;
        public IReadOnlyList<int> Succeeded => _succeeded;
        public IReadOnlyList<int> Failed => _failed;
        public IReadOnlyList<int> Skipped => _skipped;
        public IReadOnlyList<int> Unattempted => _unattempted;
        public int SettledCount => _succeeded.Count + _failed.Count + _skipped.Count;
        public string AbortReason { get; private set; } = string.Empty;
        public bool IsRunning => Phase == NonsensicalPackageImportPhase.WaitingToStart || Phase == NonsensicalPackageImportPhase.Adding;

        public static NonsensicalPackageImportMachine Start(NonsensicalKitPackageHost host, IEnumerable<int> indices)
        {
            var machine = new NonsensicalPackageImportMachine
            {
                Host = host
            };

            if (indices != null)
            {
                var seen = new HashSet<int>();
                foreach (int index in indices)
                {
                    if (index < 0 || !seen.Add(index))
                    {
                        continue;
                    }

                    machine._pending.Add(index);
                }
            }

            machine.Total = machine._pending.Count;
            if (machine._pending.Count == 0)
            {
                machine.Phase = NonsensicalPackageImportPhase.Completed;
                return machine;
            }

            machine.DequeueNext();
            machine.Phase = NonsensicalPackageImportPhase.WaitingToStart;
            return machine;
        }

        public static NonsensicalPackageImportMachine Restore(NonsensicalPackageImportSnapshot snapshot)
        {
            var machine = new NonsensicalPackageImportMachine();
            if (snapshot == null)
            {
                machine.Phase = NonsensicalPackageImportPhase.Completed;
                return machine;
            }

            machine.Host = (NonsensicalKitPackageHost)snapshot.Host;
            machine.Phase = (NonsensicalPackageImportPhase)snapshot.Phase;
            machine._currentIndex = snapshot.CurrentIndex;
            machine.Total = snapshot.Total;
            machine._startAddRejects = Math.Max(0, snapshot.StartAddRejects);
            machine.AbortReason = snapshot.AbortReason ?? string.Empty;
            CopyInto(snapshot.Pending, machine._pending);
            CopyInto(snapshot.Succeeded, machine._succeeded);
            CopyInto(snapshot.Failed, machine._failed);
            CopyInto(snapshot.Skipped, machine._skipped);
            CopyInto(snapshot.Unattempted, machine._unattempted);

            if (machine.Phase == NonsensicalPackageImportPhase.Adding)
            {
                machine.Phase = NonsensicalPackageImportPhase.WaitingToStart;
            }

            if (machine.Phase == NonsensicalPackageImportPhase.WaitingToStart && machine._currentIndex < 0)
            {
                if (machine._pending.Count > 0)
                {
                    machine.DequeueNext();
                }
                else
                {
                    machine.Phase = NonsensicalPackageImportPhase.Completed;
                }
            }

            return machine;
        }

        public NonsensicalPackageImportSnapshot ToSnapshot()
        {
            return new NonsensicalPackageImportSnapshot
            {
                Host = (int)Host,
                Phase = (int)Phase,
                CurrentIndex = _currentIndex,
                Pending = _pending.ToArray(),
                Succeeded = _succeeded.ToArray(),
                Failed = _failed.ToArray(),
                Skipped = _skipped.ToArray(),
                Unattempted = _unattempted.ToArray(),
                Total = Total,
                StartAddRejects = _startAddRejects,
                AbortReason = AbortReason ?? string.Empty
            };
        }

        public NonsensicalPackageImportCommand Tick(NonsensicalPackageImportTickContext context)
        {
            if (!IsRunning)
            {
                return NonsensicalPackageImportCommand.Wait;
            }

            if (context.CancelRequested)
            {
                Abort("用户取消了导入。");
                return NonsensicalPackageImportCommand.Wait;
            }

            if (Phase == NonsensicalPackageImportPhase.Adding)
            {
                return TickAdding(context);
            }

            return TickWaitingToStart(context);
        }

        public void ForceAbort(string reason)
        {
            if (!IsRunning)
            {
                return;
            }

            Abort(reason);
        }

        public void NotifyAddRejected(string message)
        {
            if (Phase != NonsensicalPackageImportPhase.Adding && Phase != NonsensicalPackageImportPhase.WaitingToStart)
            {
                return;
            }

            _startAddRejects++;
            if (_startAddRejects >= MaxStartAddRejects)
            {
                Abort(string.IsNullOrEmpty(message)
                    ? "Package Manager 连续拒绝新请求，已停止导入。"
                    : "Package Manager 连续拒绝新请求，已停止导入。(" + message + ")");
                return;
            }

            Phase = NonsensicalPackageImportPhase.WaitingToStart;
        }

        private NonsensicalPackageImportCommand TickAdding(NonsensicalPackageImportTickContext context)
        {
            if (context.RequestInFlight && !context.RequestCompleted)
            {
                if (context.ElapsedSeconds >= RequestTimeoutSeconds)
                {
                    if (_currentIndex >= 0)
                    {
                        _failed.Add(_currentIndex);
                        _currentIndex = -1;
                    }

                    Abort("等待 Package Manager 超时，已停止后续导入以免卡住编辑器。");
                    return NonsensicalPackageImportCommand.Wait;
                }

                return NonsensicalPackageImportCommand.Wait;
            }

            if (context.RequestInFlight && context.RequestCompleted)
            {
                if (context.RequestSkip)
                {
                    FinalizeSkip();
                }
                else
                {
                    FinalizeCurrent(context.RequestSucceeded);
                }

                return NonsensicalPackageImportCommand.Wait;
            }

            Phase = NonsensicalPackageImportPhase.WaitingToStart;
            return NonsensicalPackageImportCommand.Wait;
        }

        private NonsensicalPackageImportCommand TickWaitingToStart(NonsensicalPackageImportTickContext context)
        {
            if (_currentIndex < 0)
            {
                if (_pending.Count == 0)
                {
                    Phase = NonsensicalPackageImportPhase.Completed;
                    return NonsensicalPackageImportCommand.Wait;
                }

                DequeueNext();
            }

            if (context.CurrentUrlMissing)
            {
                FinalizeCurrent(false);
                return NonsensicalPackageImportCommand.Wait;
            }

            if (context.CurrentAlreadyEmbedded)
            {
                FinalizeSkip();
                return NonsensicalPackageImportCommand.Wait;
            }

            if (!context.EditorIdle)
            {
                if (context.SecondsInPhase >= IdleWaitTimeoutSeconds)
                {
                    Abort("编辑器长时间未空闲（仍在编译或导入），已停止后续导入以免卡住编辑器。");
                }

                return NonsensicalPackageImportCommand.Wait;
            }

            if (context.FramesInPhase < RequiredCooldownFrames)
            {
                return NonsensicalPackageImportCommand.Wait;
            }

            Phase = NonsensicalPackageImportPhase.Adding;
            return NonsensicalPackageImportCommand.StartAdd;
        }

        private int RequiredCooldownFrames
        {
            get
            {
                int shift = Math.Min(_startAddRejects, 5);
                return MinCooldownFrames * (1 << shift);
            }
        }

        private void FinalizeCurrent(bool success)
        {
            if (_currentIndex >= 0)
            {
                if (success)
                {
                    _succeeded.Add(_currentIndex);
                }
                else
                {
                    _failed.Add(_currentIndex);
                }
            }

            AdvanceAfterSettle();
        }

        private void FinalizeSkip()
        {
            if (_currentIndex >= 0)
            {
                _skipped.Add(_currentIndex);
            }

            AdvanceAfterSettle();
        }

        private void AdvanceAfterSettle()
        {
            _startAddRejects = 0;
            if (_pending.Count > 0)
            {
                DequeueNext();
                Phase = NonsensicalPackageImportPhase.WaitingToStart;
            }
            else
            {
                _currentIndex = -1;
                Phase = NonsensicalPackageImportPhase.Completed;
            }
        }

        private void DequeueNext()
        {
            _currentIndex = _pending[0];
            _pending.RemoveAt(0);
        }

        private void Abort(string reason)
        {
            AbortReason = reason ?? string.Empty;
            if (_currentIndex >= 0)
            {
                _unattempted.Add(_currentIndex);
                _currentIndex = -1;
            }

            if (_pending.Count > 0)
            {
                _unattempted.AddRange(_pending);
                _pending.Clear();
            }

            Phase = NonsensicalPackageImportPhase.Aborted;
        }

        private static void CopyInto(int[] source, List<int> target)
        {
            target.Clear();
            if (source == null || source.Length == 0)
            {
                return;
            }

            target.AddRange(source);
        }
    }
}
