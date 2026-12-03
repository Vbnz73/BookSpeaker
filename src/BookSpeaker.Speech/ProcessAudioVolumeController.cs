using System.Runtime.InteropServices;

namespace BookSpeaker.Speech;

/// <summary>
/// Управляет громкостью аудиосессий текущего процесса в реальном времени
/// через Windows Core Audio (WASAPI ISimpleAudioVolume).
/// </summary>
/// <remarks>
/// Изменение свойства SAPI.SpVoice.Volume применяется движком (особенно Silero TTS SAPI5)
/// только со следующей фразы, а не к уже воспроизводимому буферу.
/// Управление через ISimpleAudioVolume изменяет громкость воспроизведения мгновенно,
/// не прерывая речь и не затрагивая громкость других приложений Windows.
/// </remarks>
public static class ProcessAudioVolumeController
{
    private const uint ClsCtxAll = 0x17;
    private const uint DeviceStateActive = 0x00000001;

    private static readonly Guid IidAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    public static float VolumePercentToScalar(int volumePercent) =>
        Math.Clamp(volumePercent, 0, 100) / 100f;

    public static bool TrySetCurrentProcessVolume(int volumePercent) =>
        TrySetCurrentProcessVolume(volumePercent, out _);

    public static bool TrySetCurrentProcessVolume(int volumePercent, out bool updatedActiveSession)
    {
        updatedActiveSession = false;

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var level = VolumePercentToScalar(volumePercent);
        var currentPid = (uint)Environment.ProcessId;
        var updatedDefaultSession = false;

        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? devices = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

            if (enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStateActive, out devices) == 0 && devices is not null)
            {
                if (devices.GetCount(out var deviceCount) == 0)
                {
                    for (uint i = 0; i < deviceCount; i++)
                    {
                        IMMDevice? device = null;
                        try
                        {
                            if (devices.Item(i, out device) == 0 && device is not null)
                            {
                                ApplyVolumeToDevice(
                                    device,
                                    currentPid,
                                    level,
                                    ref updatedDefaultSession,
                                    ref updatedActiveSession);
                            }
                        }
                        finally
                        {
                            ReleaseCom(device);
                        }
                    }
                }
            }

            if (!updatedDefaultSession && !updatedActiveSession)
            {
                IMMDevice? defaultDevice = null;
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out defaultDevice) == 0
                        && defaultDevice is not null)
                    {
                        ApplyVolumeToDevice(
                            defaultDevice,
                            currentPid,
                            level,
                            ref updatedDefaultSession,
                            ref updatedActiveSession);
                    }
                }
                finally
                {
                    ReleaseCom(defaultDevice);
                }
            }

            return updatedDefaultSession || updatedActiveSession;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(devices);
            ReleaseCom(enumerator);
        }
    }

    private static void ApplyVolumeToDevice(
        IMMDevice device,
        uint targetPid,
        float level,
        ref bool updatedDefaultSession,
        ref bool updatedActiveSession)
    {
        object? rawManager = null;
        IAudioSessionEnumerator? sessionEnumerator = null;

        try
        {
            var iid = IidAudioSessionManager2;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out rawManager) != 0
                || rawManager is not IAudioSessionManager2 manager)
            {
                return;
            }

            var eventContext = Guid.Empty;

            // 1. Устанавливаем громкость стандартной аудиосессии процесса (работает ещё до первого звука).
            ISimpleAudioVolume? defaultVolume = null;
            try
            {
                if (manager.GetSimpleAudioVolume(IntPtr.Zero, 0, out defaultVolume) == 0 && defaultVolume is not null)
                {
                    if (defaultVolume.SetMasterVolume(level, ref eventContext) == 0)
                    {
                        updatedDefaultSession = true;
                    }
                }
            }
            catch
            {
                // Не прерываем обход активных сессий.
            }
            finally
            {
                ReleaseCom(defaultVolume);
            }

            // 2. Мгновенно обновляем все активные аудиосессии нашего процесса (включая уже играющий буфер SAPI/Silero).
            if (manager.GetSessionEnumerator(out sessionEnumerator) == 0 && sessionEnumerator is not null)
            {
                if (sessionEnumerator.GetCount(out var count) == 0)
                {
                    for (var i = 0; i < count; i++)
                    {
                        object? rawSession = null;
                        try
                        {
                            if (sessionEnumerator.GetSession(i, out rawSession) != 0 || rawSession is null)
                            {
                                continue;
                            }

                            if (rawSession is IAudioSessionControl2 control2
                                && control2.GetProcessId(out var sessionPid) == 0
                                && sessionPid == targetPid
                                && rawSession is ISimpleAudioVolume sessionVolume)
                            {
                                if (sessionVolume.SetMasterVolume(level, ref eventContext) == 0)
                                {
                                    updatedActiveSession = true;
                                }
                            }
                        }
                        catch
                        {
                            // Пропускаем отдельную сессию при ошибке доступа.
                        }
                        finally
                        {
                            ReleaseCom(rawSession);
                        }
                    }
                }
            }
        }
        catch
        {
            // Пропускаем устройство при ошибке активации.
        }
        finally
        {
            ReleaseCom(sessionEnumerator);
            ReleaseCom(rawManager);
        }
    }

    private static void ReleaseCom(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.ReleaseComObject(comObject);
            }
            catch
            {
                // Игнорируем ошибки освобождения.
            }
        }
    }

    private enum EDataFlow
    {
        Render = 0,
        Capture = 1,
        All = 2
    }

    private enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint pcDevices);

        [PreserveSig]
        int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid iid,
            uint dwClsCtx,
            IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig]
        int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);

        [PreserveSig]
        int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out ISimpleAudioVolume audioVolume);

        [PreserveSig]
        int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount(out int sessionCount);

        [PreserveSig]
        int GetSession(int sessionIndex, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // Методы IAudioSessionControl (9 слотов vtable перед методами IAudioSessionControl2).
        [PreserveSig]
        int GetState(out int pRetVal);

        [PreserveSig]
        int GetDisplayName(out IntPtr pRetVal);

        [PreserveSig]
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);

        [PreserveSig]
        int GetIconPath(out IntPtr pRetVal);

        [PreserveSig]
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);

        [PreserveSig]
        int GetGroupingParam(out Guid pRetVal);

        [PreserveSig]
        int SetGroupingParam(ref Guid @override, ref Guid eventContext);

        [PreserveSig]
        int RegisterAudioSessionNotification(IntPtr newNotifications);

        [PreserveSig]
        int UnregisterAudioSessionNotification(IntPtr newNotifications);

        // Методы IAudioSessionControl2.
        [PreserveSig]
        int GetSessionIdentifier(out IntPtr pRetVal);

        [PreserveSig]
        int GetSessionInstanceIdentifier(out IntPtr pRetVal);

        [PreserveSig]
        int GetProcessId(out uint pRetVal);
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig]
        int SetMasterVolume(float fLevel, ref Guid eventContext);

        [PreserveSig]
        int GetMasterVolume(out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid eventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
