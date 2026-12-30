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

            // исключение пишем в лог и решаем: UI-исключения терпим, фоновые — выходим осознанно.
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
                CapsLockModifier.Install(); // до MouseKeyHook; хук живёт на UI-потоке
                _globalEvents = Hook.GlobalEvents();

                // Единый экземпляр глобальных событий для всех подписок (см. комментарий к полю).
                _globalEvents = Hook.GlobalEvents();
                _globalEvents.MouseWheelExt += OnMouseWheel;   // громкость колесом при зажатом CapsLock
                _globalEvents.MouseDownExt += OnMouseDown;     // пауза средней кнопкой / трек ЛКМ-ПКМ
                _globalEvents.KeyDown += OnKeyDown;
                _globalEvents.KeyUp += OnKeyUp;

                AppLog.Info("Хуки установлены.");
            }
            catch (Exception ex)
            {
                AppLog.Error("Не удалось установить хуки", ex);
            }
        }

        private static void StopHooks()
        {
            _globalEvents?.Dispose();
            _globalEvents = null;
            CapsLockModifier.Uninstall();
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

            e.Handled = true;
            CapsLockModifier.MarkUsed();
        }

        private static void OnMouseWheel(object sender, MouseEventExtArgs e)
        {
            if (!IsCapsDown())
                return;

            e.Handled = true;
            CapsLockModifier.MarkUsed();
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

        }

        #endregion

        #region Состояние клавиш

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        /// <summary>
        /// CapsLock удержан как модификатор
        /// </summary>
        private static bool IsCapsDown() => CapsLockModifier.IsHeld;

        /// <summary>Клавиша физически удержана в данный момент.</summary>
        private static bool IsKeyDown(Keys key) => (GetKeyState((int)key) & 0x8000) != 0;

        #endregion
    }
}
