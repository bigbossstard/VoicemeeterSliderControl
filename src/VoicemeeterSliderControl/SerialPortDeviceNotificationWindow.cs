using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VoicemeeterSliderControl;

internal sealed class SerialPortDeviceNotificationWindow : NativeWindow, IDisposable
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDevNodesChanged = 0x0007;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DeviceTypeInterface = 5;

    private static readonly Guid ComPortInterfaceClass =
        new("86E0D1E0-8089-11D0-9CE4-08003E301F73");

    private IntPtr _notificationHandle;
    private bool _disposed;

    public event Action DevicesChanged;

    public SerialPortDeviceNotificationWindow()
    {
        CreateHandle(new CreateParams());
    }

    public bool RegisterForComPortNotifications()
    {
        var filter = new DeviceBroadcastDeviceInterface
        {
            Size = Marshal.SizeOf<DeviceBroadcastDeviceInterface>(),
            DeviceType = DeviceTypeInterface,
            ClassGuid = ComPortInterfaceClass
        };

        IntPtr buffer = Marshal.AllocHGlobal(filter.Size);

        try
        {
            Marshal.StructureToPtr(filter, buffer, false);
            _notificationHandle = RegisterDeviceNotification(
                Handle,
                buffer,
                0);

            if (_notificationHandle != IntPtr.Zero)
                return true;

            AppLog.Warning(
                $"Не удалось зарегистрировать уведомления COM-устройств. Win32 error: {Marshal.GetLastWin32Error()}");

            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmDeviceChange)
        {
            int eventType = message.WParam.ToInt32();

            if (eventType == DbtDevNodesChanged ||
                eventType == DbtDeviceArrival ||
                eventType == DbtDeviceRemoveComplete)
            {
                DevicesChanged?.Invoke();
            }
        }

        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_notificationHandle != IntPtr.Zero)
        {
            UnregisterDeviceNotification(_notificationHandle);
            _notificationHandle = IntPtr.Zero;
        }

        DestroyHandle();
        DevicesChanged = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceBroadcastDeviceInterface
    {
        public int Size;
        public int DeviceType;
        public int Reserved;
        public Guid ClassGuid;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotification(
        IntPtr recipient,
        IntPtr notificationFilter,
        int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterDeviceNotification(
        IntPtr notificationHandle);
}
