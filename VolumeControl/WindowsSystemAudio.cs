using System;
using System.Runtime.InteropServices;

namespace VolumeControl
{
    internal static class WindowsSystemAudio
    {
        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            void Vtbl();
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }
        // ReSharper disable once InconsistentNaming
        private static class MMDeviceEnumeratorFactory
        {
            public static IMMDeviceEnumerator CreateInstance()
            {
                // ReSharper disable once AssignNullToNotNullAttribute
                return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            }
        }
        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate([MarshalAs(UnmanagedType.LPStruct)] Guid iid,
                          int dwClsCtx, IntPtr pActivationParams,
                          [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            int GetChannelCount(ref uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, Guid pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
            int GetMasterVolumeLevel(ref float pfLevelDB);
            int GetMasterVolumeLevelScalar(ref float pfLevel);
        }

        /// <summary>
        /// Освобождает COM-объекты (Marshal.ReleaseComObject), иначе конечные точки
        /// аудиоподсистемы «держатся» до финализатора — потенциальная утечка при долгих сессиях.
        /// </summary>
        internal static void SetVolume(int level)
        {
            if (level < 0) level = 0;
            if (level > 100) level = 100;

            IMMDeviceEnumerator deviceEnumerator = null;
            IMMDevice speakers = null;
            object aepvObj = null;
            try
            {
                deviceEnumerator = MMDeviceEnumeratorFactory.CreateInstance();
                const int eRender = 0;
                const int eMultimedia = 1;
                deviceEnumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out speakers);
                speakers.Activate(typeof(IAudioEndpointVolume).GUID, 0, IntPtr.Zero, out aepvObj);
                var aepv = (IAudioEndpointVolume)aepvObj;
                aepv.SetMasterVolumeLevelScalar(level / 100f, Guid.Empty);
            }
            catch (Exception ex)
            {
                AppLog.Error("SetVolume не удалась", ex);
            }
            finally
            {
                Release(aepvObj);
                Release(speakers);
                Release(deviceEnumerator);
            }
        }

        internal static int GetVolume()
        {
            IMMDeviceEnumerator deviceEnumerator = null;
            IMMDevice speakers = null;
            object aepvObj = null;
            try
            {
                float currentLevel = 0f;
                deviceEnumerator = MMDeviceEnumeratorFactory.CreateInstance();
                const int eRender = 0;
                const int eMultimedia = 1;
                deviceEnumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out speakers);
                speakers.Activate(typeof(IAudioEndpointVolume).GUID, 0, IntPtr.Zero, out aepvObj);
                var aepv = (IAudioEndpointVolume)aepvObj;
                aepv.GetMasterVolumeLevelScalar(ref currentLevel);
                return (int)(100 * currentLevel);  // 0 - 100
            }
            catch (Exception ex)
            {
                AppLog.Error("GetVolume не удалась", ex);
                return -1;
            }
            finally
            {
                Release(aepvObj);
                Release(speakers);
                Release(deviceEnumerator);
            }
        }

        private static void Release(object comObject)
        {
            if (comObject == null) return;
            try
            {
                while (Marshal.ReleaseComObject(comObject) > 0) { }
            }
            catch
            {
                // объект мог быть уже освобождён RCW-ом
            }
        }
    }
}