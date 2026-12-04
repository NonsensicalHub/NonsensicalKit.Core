using System.Linq;
using NUnit.Framework;

namespace NonsensicalKit.Core.Editor.Tests
{
    public class NonsensicalPackageImportMachineTest
    {
        [Test]
        public void Start_EmptyIndices_CompletesImmediately()
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitCode, new int[0]);
            Assert.AreEqual(NonsensicalPackageImportPhase.Completed, machine.Phase);
            Assert.IsFalse(machine.IsRunning);
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, machine.Tick(IdleReady()));
        }

        [Test]
        public void Waiting_NotIdle_DoesNotStartAdd()
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitHub, new[] { 0, 1 });
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = false,
                FramesInPhase = 100
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);
            Assert.AreEqual(0, machine.CurrentIndex);
        }

        [Test]
        public void Waiting_IdleStuckTooLong_AbortsWholeImport()
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitCode, new[] { 0, 1 });
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = false,
                SecondsInPhase = NonsensicalPackageImportMachine.IdleWaitTimeoutSeconds
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.Aborted, machine.Phase);
            CollectionAssert.AreEqual(new[] { 0, 1 }, machine.Unattempted.ToArray());
            Assert.IsTrue(machine.AbortReason.Contains("空闲"));
        }

        [Test]
        public void Waiting_CooldownNotMet_DoesNotStartAdd()
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitCode, new[] { 0 });
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                FramesInPhase = NonsensicalPackageImportMachine.MinCooldownFrames - 1
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);
        }

        [Test]
        public void Waiting_IdleAndCooldown_StartsAdd()
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitCode, new[] { 2, 4 });
            var command = machine.Tick(IdleReady());
            Assert.AreEqual(NonsensicalPackageImportCommand.StartAdd, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.Adding, machine.Phase);
            Assert.AreEqual(2, machine.CurrentIndex);
        }

        [Test]
        public void Adding_NotCompleted_UnderTimeout_Waits()
        {
            var machine = StartAdding(0, 1);
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                RequestInFlight = true,
                RequestCompleted = false,
                ElapsedSeconds = NonsensicalPackageImportMachine.RequestTimeoutSeconds - 1
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.Adding, machine.Phase);
            Assert.IsTrue(machine.IsRunning);
        }

        [Test]
        public void Adding_Timeout_AbortsAndDoesNotStartNext()
        {
            var machine = StartAdding(0, 1, 2);
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                RequestInFlight = true,
                RequestCompleted = false,
                ElapsedSeconds = NonsensicalPackageImportMachine.RequestTimeoutSeconds
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.Aborted, machine.Phase);
            Assert.IsFalse(machine.IsRunning);
            Assert.AreEqual(1, machine.Failed.Count);
            Assert.AreEqual(0, machine.Failed[0]);
            CollectionAssert.AreEqual(new[] { 1, 2 }, machine.Unattempted.ToArray());
            Assert.IsTrue(machine.AbortReason.Contains("超时"));
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, machine.Tick(IdleReady()));
        }

        [Test]
        public void Adding_Success_RecordsAndWaitsBeforeNext()
        {
            var machine = StartAdding(0, 1);
            var command = machine.Tick(Completed(true));
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);
            CollectionAssert.AreEqual(new[] { 0 }, machine.Succeeded.ToArray());
            Assert.AreEqual(1, machine.CurrentIndex);
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                FramesInPhase = 0
            }));
        }

        [Test]
        public void Adding_Failure_ContinuesRemainingAfterCooldown()
        {
            var machine = StartAdding(0, 1, 2);
            machine.Tick(Completed(false));
            CollectionAssert.AreEqual(new[] { 0 }, machine.Failed.ToArray());
            Assert.AreEqual(0, machine.Succeeded.Count);
            Assert.AreEqual(1, machine.CurrentIndex);
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);

            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                FramesInPhase = 0
            }));
            Assert.AreEqual(NonsensicalPackageImportCommand.StartAdd, machine.Tick(IdleReady()));
            Assert.AreEqual(1, machine.CurrentIndex);
            Assert.AreEqual(NonsensicalPackageImportPhase.Adding, machine.Phase);
        }

        [Test]
        public void Adding_LastPackageFailure_CompletesNotAbort()
        {
            var machine = StartAdding(3);
            machine.Tick(Completed(false));
            Assert.AreEqual(NonsensicalPackageImportPhase.Completed, machine.Phase);
            Assert.AreEqual(1, machine.Failed.Count);
            Assert.AreEqual(0, machine.Succeeded.Count);
            Assert.IsFalse(machine.IsRunning);
        }

        [Test]
        public void EmptyUrl_SkipsWithoutStartAdd()
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitCode, new[] { 0, 1 });
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                FramesInPhase = 100,
                CurrentUrlMissing = true
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            CollectionAssert.AreEqual(new[] { 0 }, machine.Failed.ToArray());
            Assert.AreEqual(1, machine.CurrentIndex);
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);
        }

        [Test]
        public void AlreadyEmbedded_SkipsWithoutStartAdd()
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitCode, new[] { 0, 1 });
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                FramesInPhase = 100,
                CurrentAlreadyEmbedded = true
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            CollectionAssert.AreEqual(new[] { 0 }, machine.Skipped.ToArray());
            Assert.AreEqual(0, machine.Failed.Count);
            Assert.AreEqual(1, machine.CurrentIndex);
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);
        }

        [Test]
        public void Adding_EmbeddedError_CountsAsSkip()
        {
            var machine = StartAdding(0, 1);
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                RequestInFlight = true,
                RequestCompleted = true,
                RequestSkip = true
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            CollectionAssert.AreEqual(new[] { 0 }, machine.Skipped.ToArray());
            Assert.AreEqual(0, machine.Failed.Count);
            Assert.AreEqual(1, machine.CurrentIndex);
        }

        [Test]
        public void Cancel_DuringAdd_DoesNotStartNext()
        {
            var machine = StartAdding(0, 1);
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                RequestInFlight = true,
                CancelRequested = true
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.Aborted, machine.Phase);
            CollectionAssert.AreEqual(new[] { 0, 1 }, machine.Unattempted.ToArray());
            Assert.AreEqual(0, machine.Failed.Count);
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, machine.Tick(IdleReady()));
        }

        [Test]
        public void LostRequest_RetriesCurrentAfterCooldown_NotTimeout()
        {
            var machine = StartAdding(1, 2);
            var command = machine.Tick(new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                RequestInFlight = false,
                ElapsedSeconds = NonsensicalPackageImportMachine.RequestTimeoutSeconds + 10,
                FramesInPhase = 100
            });
            Assert.AreEqual(NonsensicalPackageImportCommand.Wait, command);
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);
            Assert.AreEqual(1, machine.CurrentIndex);
            Assert.AreEqual(NonsensicalPackageImportCommand.StartAdd, machine.Tick(IdleReady()));
        }

        [Test]
        public void AddRejected_RetriesSamePackageThenAbortsWholeImport()
        {
            var machine = StartAdding(0, 1);
            for (int i = 0; i < NonsensicalPackageImportMachine.MaxStartAddRejects - 1; i++)
            {
                machine.NotifyAddRejected("busy");
                Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, machine.Phase);
                Assert.AreEqual(0, machine.CurrentIndex);
            }

            machine.NotifyAddRejected("busy");
            Assert.AreEqual(NonsensicalPackageImportPhase.Aborted, machine.Phase);
            Assert.IsTrue(machine.AbortReason.Contains("拒绝"));
            CollectionAssert.AreEqual(new[] { 0, 1 }, machine.Unattempted.ToArray());
        }

        [Test]
        public void Restore_AddingSnapshot_RetriesInsteadOfAssumingInFlight()
        {
            var original = StartAdding(2, 3);
            var restored = NonsensicalPackageImportMachine.Restore(original.ToSnapshot());
            Assert.AreEqual(NonsensicalPackageImportPhase.WaitingToStart, restored.Phase);
            Assert.AreEqual(2, restored.CurrentIndex);
            CollectionAssert.AreEqual(new[] { 3 }, restored.Pending.ToArray());
            Assert.AreEqual(NonsensicalPackageImportCommand.StartAdd, restored.Tick(IdleReady()));
        }

        [Test]
        public void Snapshot_RoundTrip_PreservesCountsAndQueue()
        {
            var machine = StartAdding(0, 1, 2);
            machine.Tick(Completed(false));
            var restored = NonsensicalPackageImportMachine.Restore(machine.ToSnapshot());
            Assert.AreEqual(machine.Phase, restored.Phase);
            Assert.AreEqual(machine.CurrentIndex, restored.CurrentIndex);
            Assert.AreEqual(machine.Host, restored.Host);
            CollectionAssert.AreEqual(machine.Failed.ToArray(), restored.Failed.ToArray());
            CollectionAssert.AreEqual(machine.Pending.ToArray(), restored.Pending.ToArray());
            Assert.AreEqual(3, restored.Total);
        }

        private static NonsensicalPackageImportMachine StartAdding(params int[] indices)
        {
            var machine = NonsensicalPackageImportMachine.Start(NonsensicalKitPackageHost.GitCode, indices);
            Assert.AreEqual(NonsensicalPackageImportCommand.StartAdd, machine.Tick(IdleReady()));
            return machine;
        }

        private static NonsensicalPackageImportTickContext IdleReady()
        {
            return new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                FramesInPhase = NonsensicalPackageImportMachine.MinCooldownFrames
            };
        }

        private static NonsensicalPackageImportTickContext Completed(bool success)
        {
            return new NonsensicalPackageImportTickContext
            {
                EditorIdle = true,
                RequestInFlight = true,
                RequestCompleted = true,
                RequestSucceeded = success
            };
        }
    }
}
