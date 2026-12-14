using UnityEngine;
#if ENABLE_INPUT_SYSTEM && NSK_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace NonsensicalKit.Setting
{
    /// <summary>
    /// 兼容新旧输入系统的按键检测。
    /// Esc 在光标锁定时会被引擎用来解锁，旧 Input.GetKeyDown 收不到，需额外判断。
    /// </summary>
    public static class SettingInput
    {
        private static int _consumedFrame = -1;
        private static CursorLockMode _prevLock;

        public static bool GetKeyDown(KeyCode key)
        {
            int frame = Time.frameCount;
            if (frame == _consumedFrame)
            {
                return false;
            }

            bool unlocked = _prevLock == CursorLockMode.Locked &&
                            Cursor.lockState != CursorLockMode.Locked;
            _prevLock = Cursor.lockState;

            bool pressed = ReadKeyDown(key);
            if (!pressed && key == KeyCode.Escape && unlocked)
            {
                pressed = true;
            }

            if (pressed)
            {
                _consumedFrame = frame;
            }

            return pressed;
        }

        private static bool ReadKeyDown(KeyCode key)
        {
#if ENABLE_INPUT_SYSTEM && NSK_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                Key mapped;
                if (TryMap(key, out mapped) && kb[mapped].wasPressedThisFrame)
                {
                    return true;
                }
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                return Input.GetKeyDown(key);
            }
            catch
            {
                return false;
            }
#else
            return false;
#endif
        }

        public static bool GetGuiKeyDown(KeyCode key)
        {
            Event current = Event.current;
            if (current == null || current.type != EventType.KeyDown)
            {
                return false;
            }

            if (current.keyCode != key)
            {
                return false;
            }

            if (Time.frameCount == _consumedFrame)
            {
                return false;
            }

            _consumedFrame = Time.frameCount;
            current.Use();
            return true;
        }

#if ENABLE_INPUT_SYSTEM && NSK_INPUT_SYSTEM
        private static bool TryMap(KeyCode key, out Key mapped)
        {
            mapped = Key.None;
            switch (key)
            {
                case KeyCode.F1: mapped = Key.F1; return true;
                case KeyCode.F2: mapped = Key.F2; return true;
                case KeyCode.F3: mapped = Key.F3; return true;
                case KeyCode.F4: mapped = Key.F4; return true;
                case KeyCode.F5: mapped = Key.F5; return true;
                case KeyCode.F6: mapped = Key.F6; return true;
                case KeyCode.F7: mapped = Key.F7; return true;
                case KeyCode.F8: mapped = Key.F8; return true;
                case KeyCode.F9: mapped = Key.F9; return true;
                case KeyCode.F10: mapped = Key.F10; return true;
                case KeyCode.F11: mapped = Key.F11; return true;
                case KeyCode.F12: mapped = Key.F12; return true;
                case KeyCode.Escape: mapped = Key.Escape; return true;
                case KeyCode.Tab: mapped = Key.Tab; return true;
                case KeyCode.Return: mapped = Key.Enter; return true;
                default:
                    return false;
            }
        }
#endif
    }
}
