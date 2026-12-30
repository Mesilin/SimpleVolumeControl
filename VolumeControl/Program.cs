using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Gma.System.MouseKeyHook;

namespace VolumeControl
{
    internal static class Program
    {
        // ВАЖНО: хук держим в статическом поле всё время работы.
        // MouseKeyHook при Dispose выключает нативный хук, а если его соберёт GC раньше времени —
        // часть подписок молча отваливается (например, стрелки перестают работать, а колесо — нет).
        private static IKeyboardMouseEvents _globalEvents;
        //private static IntPtr _keyboardHookId = IntPtr.Zero;
        //private static LowLevelKeyboardProc _keyboardHookProc; // делегат живёт всё приложение (иначе GC)
        private static Semaphore _singleInstanceLock;          // должен жить всё приложение!

        [STAThread]
        private static void Main()
        {
            // ВАЖНО: семафор нельзя отдавать using/Dispose до конца работы приложения —
            // иначе вторая копия сможет запуститься параллельно.
            _singleInstanceLock = new Semaphore(1, 1, "SimpleMouseVolumeControl");
            if (!_singleInstanceLock.WaitOne(0))
            {
                MessageBox.Show("Программа уже запущена.", "SimpleVolumeControl",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            AppLog.Info($"Старт. Версия {FileVersion()}, PID {Environment.ProcessId}");

            // Любое непойманное исключение раньше молча убивало процесс (поэтому «исчезает из трея»).
            // Теперь пишем в лог и решаем: UI-исключения терпим, фоновые — выходим осознанно.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
                AppLog.Error("Необработанное исключение в потоке UI (приложение продолжит работу)", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                AppLog.Error($"Критическое исключение, процесс завершится ({e.IsTerminating})",
                    e.ExceptionObject as Exception);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            StartHooks();
            Application.Run(new SettingsForm2());

            StopHooks();
            AppLog.Info("Корректный выход из приложения.");
        }

        private static string FileVersion()
        {
            try
            {
                return FileVersionInfo.GetVersionInfo(Application.ExecutablePath).FileVersion ?? "?";
            }
            catch
            {
                return "?";
            }
        }

        #region Подписка на события

        private static void StartHooks()
        {
            try
            {
                // Единый экземпляр глобальных событий для всех подписок (см. комментарий к полю).
                _globalEvents = Hook.GlobalEvents();
                _globalEvents.MouseWheelExt += OnMouseWheel;   // громкость колесом при зажатом CapsLock
                _globalEvents.MouseDownExt += OnMouseDown;     // пауза средней кнопкой / трек ЛКМ-ПКМ

                // Стрелочные последовательности (вниз->вверх = пауза, право+лево / лево+право = трек).
                // Реализованы СВОИМ состоянием на KeyDown/KeyUp, а не чужим OnCombination:
                // - у библиотечного Combination есть баг в GetHashCode (Chord.cs), из-за которого
                //   двухклавишные комбинации иногда не срабатывают;
                // - OnCombination глушит обычные одиночные нажатия стрелок.
                _globalEvents.KeyDown += OnKeyDown;
                _globalEvents.KeyUp += OnKeyUp;

                //// Отдельный низкоуровневый клавиатурный хук остаётся только для ScrollLock -> Mute
                //// (MouseKeyHook не отдаёт события Lock-клавиш в KeyDown).
                //if (Properties.Settings.Default.MuteOnScrollLock)
                //    InstallKeyboardHook();

                AppLog.Info("Хуки установлены.");
            }
            catch (Exception ex)
            {
                AppLog.Error("Не удалось установить хуки", ex);
            }
        }

        private static void StopHooks()
        {
            //UninstallKeyboardHook();
            _globalEvents?.Dispose();
            _globalEvents = null;
        }

        #region Стрелочные последовательности и сочетания (состояние на KeyDown/KeyUp)

        // Как это работает:
        //  - «Стрелка вниз, затем сразу вверх» (интервал <= ArrowSequenceWindowMs) -> Play/Pause.
        //    Это именно ПОСЛЕДОВАТЕЛЬНОСТЬ, а не сочетание: одиночная «вниз» не трогается,
        //    поэтому текст/игра не ломаются.
        //  - Право+Лево и Лево+Право — СОЧЕТАНИЯ (обе удерживаются одновременно) -> Next/Prev.
        //    Одиночные стрелки при этом проходят насквозь.
        private const int ARROW_SEQUENCE_WINDOW_MS = 300;

        private static readonly Stopwatch ArrowTimer = new();
        private static Keys _lastArrowDown = Keys.None;

        private static void OnKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Down:
                    // запоминаем момент нажатия; само нажатие НЕ глушим
                    _lastArrowDown = Keys.Down;
                    ArrowTimer.Restart();
                    return;

                case Keys.Up:
                    if (_lastArrowDown == Keys.Down && ArrowTimer.ElapsedMilliseconds <= ARROW_SEQUENCE_WINDOW_MS)
                    {
                        _lastArrowDown = Keys.None;
                        Safe(MediaKeys.MediaPlayPause, "Down->Up -> Play/Pause");
                        e.Handled = true; // глушим только завершение последовательности
                    }
                    return;

                case Keys.Left when IsKeyDown(Keys.Right):
                    Safe(MediaKeys.MediaNextTrack, "Right+Left -> Next");
                    e.Handled = true;
                    return;

                case Keys.Right when IsKeyDown(Keys.Left):
                    Safe(MediaKeys.MediaPrevTrack, "Left+Right -> Prev");
                    e.Handled = true;
                    return;
            }
        }

        private static void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == _lastArrowDown)
                _lastArrowDown = Keys.None;
        }

        #endregion

        private static void Safe(byte vk, string description)
        {
            try
            {
                MediaKeys.Press(vk);
                AppLog.Info($"Действие: {description}");
            }
            catch (Exception ex)
            {
                AppLog.Error($"Действие {description} завершилось ошибкой", ex);
            }
        }

        #endregion

        #region Мышь

        private static void OnMouseDown(object sender, MouseEventExtArgs e)
        {
            if (!IsCapsDown())
                return;

            e.Handled = true;
            switch (e.Button)
            {
                case MouseButtons.Middle:
                    Safe(MediaKeys.MediaPlayPause, "Middle -> Play/Pause");
                    e.Handled= true;
                    break;
                case MouseButtons.Left:
                    Safe(MediaKeys.MediaNextTrack, "Left -> Next");
                    e.Handled= true;
                    break;
                case MouseButtons.Right:
                    Safe(MediaKeys.MediaPrevTrack, "Right -> Prev");
                    e.Handled= true;
                    break;
                default:
                    return; // боковые X-кнопки и прочее не трогаем
            }

            MediaKeys.TurnOffCapsLockIfOn();
        }

        private static void OnMouseWheel(object sender, MouseEventExtArgs e)
        {
            if (!IsCapsDown())
                return;

            e.Handled = true;
            try
            {
                if (Properties.Settings.Default.IsAlternativeVolumeControl)
                {
                    // Прямое управление endpoint-громкостью (IMMDevice API)
                    int current = WindowsSystemAudio.GetVolume();
                    if (current < 0)
                        AppLog.Error("GetVolume вернул -1: аудио-устройство недоступно");
                    else
                        WindowsSystemAudio.SetVolume(Math.Clamp(current + (e.Delta > 0 ? 3 : -3), 0, 100));
                }
                else
                {
                    // Стандартный системный оверлей Windows
                    MediaKeys.Press(e.Delta > 0 ? MediaKeys.VolumeUp : MediaKeys.VolumeDown);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Ошибка регулировки громкости", ex);
            }

            MediaKeys.TurnOffCapsLockIfOn();
        }

        #endregion

        #region Клавиатурный хук (ScrollLock -> Mute при зажатом CapsLock)

        //private const int WH_KEYBOARD_LL = 13;
        //private const int WM_KEYDOWN = 0x0100;
        //private const int WM_SYSKEYDOWN = 0x0104;

        //private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        //private static void InstallKeyboardHook()
        //{
        //    // Делегат ОБЯЗАТЕЛЬНО держим в статическом поле: если его соберёт GC,
        //    // Windows вызовет метод по «висячему» указателю — недетерминированный краш.
        //    _keyboardHookProc = HookCallback;
        //    using var curProcess = Process.GetCurrentProcess();
        //    using var curModule = curProcess.MainModule;
        //    _keyboardHookId = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardHookProc,
        //        GetModuleHandle(curModule.ModuleName), 0);
        //    if (_keyboardHookId == IntPtr.Zero)
        //        AppLog.Error($"SetWindowsHookEx не удалась, Win32Error={Marshal.GetLastWin32Error()}");
        //}

        //private static void UninstallKeyboardHook()
        //{
        //    if (_keyboardHookId != IntPtr.Zero)
        //    {
        //        UnhookWindowsHookEx(_keyboardHookId);
        //        _keyboardHookId = IntPtr.Zero;
        //    }
        //}

        //private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        //{
        //    // Обработчик низкоуровневого хука обязан быть быстрым и никогда не бросать исключений.
        //    if (nCode >= 0 && IsCapsDown() &&
        //        (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        //    {
        //        Keys vkCode = (Keys)Marshal.ReadInt32(lParam);
        //        // Только ScrollLock -> Mute (настраиваемая опция). Стрелки обрабатывает
        //        // управляемый KeyDown выше — два перехватчика одних и тех же клавиш конфликтуют.
        //        byte action = vkCode == Keys.Scroll ? MediaKeys.VolumeMute : (byte)0;

        //        if (action != 0)
        //        {
        //            MediaKeys.Press(action);
        //            MediaKeys.TurnOffCapsLockIfOn();
        //            return (IntPtr)1; // гасим исходное нажатие
        //        }
        //    }
        //    return CallNextHookEx(_keyboardHookId, nCode, wParam, lParam);
        //}

        //[DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        //private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        //[DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        //[return: MarshalAs(UnmanagedType.Bool)]
        //private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        //[DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        //private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        //[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        //private static extern IntPtr GetModuleHandle(string lpModuleName);

        #endregion

        #region Состояние клавиш

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        /// <summary>CapsLock физически удержан (а не просто включён как переключатель).</summary>
        private static bool IsCapsDown() => IsKeyDown(Keys.CapsLock);

        /// <summary>Клавиша физически удержана в данный момент.</summary>
        private static bool IsKeyDown(Keys key) => (GetKeyState((int)key) & 0x8000) != 0;

        #endregion
    }
}
