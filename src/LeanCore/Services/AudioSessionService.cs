using System.Runtime.InteropServices;

namespace LeanCore.Services;

public interface IAudioSessionDetector
{
    IReadOnlySet<uint> GetActiveAudioProcessIds();
}

/// <summary>
/// Queries Windows Core Audio API across active render endpoints to detect processes currently playing audio.
/// </summary>
public sealed class CoreAudioSessionDetector : IAudioSessionDetector
{
    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    private const uint CLSCTX_ALL = 23;
    private const uint DEVICE_STATE_ACTIVE = 0x00000001;

    public IReadOnlySet<uint> GetActiveAudioProcessIds()
    {
        var activePids = new HashSet<uint>();
        object? enumeratorObj = null;
        IMMDeviceCollection? collection = null;

        try
        {
            Type? enumeratorType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
            if (enumeratorType == null) return activePids;

            enumeratorObj = Activator.CreateInstance(enumeratorType);
            if (enumeratorObj is not IMMDeviceEnumerator deviceEnumerator) return activePids;

            int hr = deviceEnumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out collection);
            if (hr != 0 || collection == null) return activePids;

            if (collection.GetCount(out uint deviceCount) != 0) return activePids;

            for (uint i = 0; i < deviceCount; i++)
            {
                IMMDevice? device = null;
                object? managerObj = null;
                IAudioSessionEnumerator? sessionEnum = null;

                try
                {
                    if (collection.Item(i, out device) != 0 || device == null) continue;

                    Guid iid = IidAudioSessionManager2;
                    if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out managerObj) != 0 ||
                        managerObj is not IAudioSessionManager2 sessionManager)
                    {
                        continue;
                    }

                    if (sessionManager.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                    {
                        continue;
                    }

                    if (sessionEnum.GetCount(out int sessionCount) != 0) continue;

                    for (int s = 0; s < sessionCount; s++)
                    {
                        IAudioSessionControl? ctrl = null;
                        try
                        {
                            if (sessionEnum.GetSession(s, out ctrl) != 0 || ctrl == null) continue;
                            if (ctrl.GetState(out AudioSessionState state) != 0) continue;
                            if (state != AudioSessionState.AudioSessionStateActive) continue;

                            if (ctrl is IAudioSessionControl2 ctrl2 && ctrl2.GetProcessId(out uint pid) == 0 && pid > 0)
                            {
                                activePids.Add(pid);
                            }
                        }
                        finally
                        {
                            ReleaseCom(ctrl);
                        }
                    }
                }
                finally
                {
                    ReleaseCom(sessionEnum);
                    ReleaseCom(managerObj);
                    ReleaseCom(device);
                }
            }
        }
        catch
        {
        }
        finally
        {
            ReleaseCom(collection);
            ReleaseCom(enumeratorObj);
        }

        return activePids;
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { }
        }
    }

    private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }

    private enum AudioSessionState
    {
        AudioSessionStateInactive = 0,
        AudioSessionStateActive = 1,
        AudioSessionStateExpired = 2
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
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
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig]
        int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);

        [PreserveSig]
        int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);

        [PreserveSig]
        int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount(out int SessionCount);

        [PreserveSig]
        int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out AudioSessionState pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out AudioSessionState pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }
}
