using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;

// Only registers new, fixed-name Windows services. Never modifies the IIS or legacy API service.
internal sealed class NewService : IDisposable
{
    private const string Api = "advapi32.dll";
    [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string machine, string database, int access);
    [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateService(IntPtr scm, string name, string title, int access, int kind,
        int start, int error, string binary, string group, IntPtr tag, string dependencies, string account, string password);
    [DllImport(Api, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig2(IntPtr svc, int field, ref Recovery data);
    [DllImport(Api, SetLastError = true)]
    private static extern bool DeleteService(IntPtr svc);
    [DllImport(Api)]
    private static extern bool CloseServiceHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)]
    private struct Recovery
    {
        public int Reset;
        public IntPtr Reboot, Command;
        public int Count;
        public IntPtr Actions;
    }
    private IntPtr handle;
    private readonly string name;
    internal string Account { get { return @"NT SERVICE\" + name; } }

    internal NewService(string id, string title, string binary)
    {
        name = id;
        var scm = OpenSCManager(null, null, 3);
        if (scm == IntPtr.Zero) throw new Win32Exception();
        try
        {
            // SERVICE_CHANGE_CONFIG | SERVICE_START | DELETE, own process, auto start.
            handle = CreateService(scm, id, title, 0x10012, 16, 2, 1, binary,
                null, IntPtr.Zero, null, Account, null);
            if (handle == IntPtr.Zero) throw new Win32Exception();
        }
        finally { CloseServiceHandle(scm); }
    }

    internal void Start()
    {
        var actions = new int[] { 1, 15000, 1, 60000, 1, 180000 };
        var pinned = GCHandle.Alloc(actions, GCHandleType.Pinned);
        try
        {
            var config = new Recovery { Reset = 86400, Count = 3, Actions = pinned.AddrOfPinnedObject() };
            if (!ChangeServiceConfig2(handle, 2, ref config)) throw new Win32Exception();
        }
        finally { pinned.Free(); }
        using (var service = new ServiceController(name))
        {
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(25));
        }
    }

    // Used only for an incomplete first install, and only for services created by this process.
    internal void RollBack()
    {
        try
        {
            using (var service = new ServiceController(name))
            {
                if (service.Status == ServiceControllerStatus.Running) service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
            }
        }
        finally { if (!DeleteService(handle)) throw new Win32Exception(); }
    }

    public void Dispose()
    {
        if (handle != IntPtr.Zero) CloseServiceHandle(handle);
        handle = IntPtr.Zero;
    }
}
