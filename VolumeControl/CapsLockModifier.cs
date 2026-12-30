using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VolumeControl
{
    /// <summary>
    /// CapsLock как «чистый» модификатор: физические нажатия гасятся в LL-хуке,
    /// поэтому Windows НЕ переключает toggled-состояние — оно остаётся таким,
    /// каким было до регулировки громкости (и во время неё тоже).
    /// Одиночный тап (без колеса/кнопок/других клавиш) эмулируется через SendInput,
    /// чтобы обычная функция CapsLock сохранялась.
    /// </summary>
    internal static class CapsLockModifier
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const uint LLKHF_INJECTED = 0x10;
        private const int VK_CAPITAL = 0x14;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        // Делегат и хук — в статических полях на всё время работы (иначе GC «съест» колбэк).
        private static readonly LowLevelKeyboardProc _proc = HookCallback;
        private static IntPtr _hookId = IntPtr.Zero;

        private static bool _held; // CapsLock физически удержан (ввод погашен нами)
        private static bool _used; // за время удержания был модификаторный сценарий

        /// <summary>
        /// CapsLock удержан. GetKeyState/GetAsyncKeyState здесь НЕ годятся:
        /// погашенный хуком ввод не обновляет системное состояние клавиш.
        /// </summary>
        public static bool IsHeld => _held;

        /// <summary>Отметить использование как модификатора (колесо, кнопки мыши).</summary>
        public static void MarkUsed() => _used = true;

        public static void Install()
        {
            if (_hookId != IntPtr.Zero) return;
            _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hookId == IntPtr.Zero)
                AppLog.Error($"SetWindowsHookEx(WH_KEYBOARD_LL) не удался, Win32Error={Marshal.GetLastWin32Error()}");
        }

        public static void Uninstall()
        {
            if (_hookId == IntPtr.Zero) return;
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
            _held = false;
            _used = false;
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                // Свои инъекции (эмуляция тапа, медиа-клавиши) и чужой синтетический ввод пропускаем.
                if ((info.flags & LLKHF_INJECTED) == 0)
                {
                    int msg = (int)wParam;
                    bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                    if (info.vkCode == VK_CAPITAL)
                    {
                        if (isDown)
                        {
                            if (!_held) { _held = true; _used = false; }
                            return (IntPtr)1; // гасим и первое нажатие, и автоповторы
                        }
                        if (isUp && _held)
                        {
                            bool wasUsed = _used;
                            _held = false;
                            _used = false;
                            if (!wasUsed)
                                MediaKeys.Press((byte)Keys.CapsLock, extended: false); // чистый тап
                            return (IntPtr)1;
                        }
                    }
                    else if (_held && isDown)
                    {
                        // Любая другая клавиша при удержанном Caps — тоже использование модификатора.
                        _used = true;
                    }
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
    }
}