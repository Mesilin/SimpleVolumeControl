using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VolumeControl
{
    /// <summary>
    /// Отправка системных мультимедийных/громкостных клавиш (VK_ коды) через SendInput.
    /// keybd_event устарел, SendInput — современный аналог.
    /// </summary>
    internal static class MediaKeys
    {
        public const byte VolumeMute = (byte)Keys.VolumeMute;      // 0xAD
        public const byte VolumeDown = (byte)Keys.VolumeDown;      // 0xAE
        public const byte VolumeUp = (byte)Keys.VolumeUp;        // 0xAF
        public const byte MediaNextTrack = (byte)Keys.MediaNextTrack;  // 0xB0
        public const byte MediaPrevTrack = (byte)Keys.MediaPreviousTrack;  // 0xB1
        public const byte MediaStop = (byte)Keys.MediaStop;       // 0xB2
        public const byte MediaPlayPause = (byte)Keys.MediaPlayPause;  // 0xB3

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x1;
        private const uint KEYEVENTF_KEYUP = 0x2;

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        /// <summary>
        /// Полностью подавляет нажатие клавиши: Down + Up одним вызовом SendInput.
        /// Для мультимедийных VK-кодов это безопасно — приложение-плеер получит корректное событие.
        /// </summary>
        public static void Press(byte vkCode)
        {
            var inputs = new[]
            {
                MakeKey(vkCode, KEYEVENTF_EXTENDEDKEY),
                MakeKey(vkCode, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
            };
            if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
                AppLog.Error($"SendInput(0x{vkCode:X2}) вернул ошибку, Win32Error={Marshal.GetLastWin32Error()}");
        }

        private static INPUT MakeKey(ushort vk, uint flags) => new()
        {
            type = INPUT_KEYBOARD,
            U = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                }
            }
        };

        /// <summary>
        /// Если CapsLock включён — выключает его (посылает реальный нажатие/отжатие клавиши).
        /// Нужен, потому что колесо с CapsLock используется как «громкость», а toggled-состояние
        /// CapsLock при этом мешало бы обычному набору текста.
        /// </summary>
        public static void TurnOffCapsLockIfOn()
        {
            if (Control.IsKeyLocked(Keys.CapsLock))
                Press((byte)Keys.CapsLock);
        }
    }
}
