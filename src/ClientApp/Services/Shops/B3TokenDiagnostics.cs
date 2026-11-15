#if WINDOWS
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace eShop.ClientApp.Services.Shops;

internal static class B3TokenDiagnostics
{
    internal static void RecordEnvironment()
    {
        Write($"run pid={Environment.ProcessId}");
        Inspect("token", () =>
        {
            using var identity = WindowsIdentity.GetCurrent();
            var token = identity.AccessToken;
            ReadToken(token, 29, "TokenIsAppContainer", buffer => (Marshal.ReadInt32(buffer) != 0).ToString());
            ReadToken(token, 25, "TokenIntegrityLevel", ReadSid);
            ReadToken(token, 11, "TokenRestrictedSids", ReadGroups);
            ReadToken(token, 18, "TokenElevationType", buffer =>
            {
                var type = Marshal.ReadInt32(buffer);
                return type switch { 1 => "Default(1)", 2 => "Full(2)", 3 => "Limited(3)", _ => type.ToString() };
            });
            ReadToken(token, 1, "TokenUser", ReadSid);
        });
        InspectParent("LOCALAPPDATA", () => Environment.GetEnvironmentVariable("LOCALAPPDATA"));
        InspectParent("TEMP", () => Environment.GetEnvironmentVariable("TEMP"));
        InspectParent("base", () => AppContext.BaseDirectory);
    }

    internal static void RecordCandidate(int index, string path)
    {
        if (Path.GetDirectoryName(path) is { } parent)
            InspectDirectory($"candidate={index} parent", parent);
        InspectDirectory($"candidate={index} PrivateMessages", path);
    }

    private static void InspectParent(string label, Func<string?> getPath) => Inspect(label, () =>
    {
        var path = getPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            Write($"{label} path=<unset>");
            return;
        }

        InspectDirectory(label, path);
        // The probe never creates a mailbox directory. The resolver handles actual creation.
        InspectDirectory($"{label} PrivateMessages", Path.Combine(path, "PrivateMessages"));
    });

    private static void InspectDirectory(string label, string path)
    {
        Write($"{label} path={path} exists={Directory.Exists(path)}");
        Inspect($"{label} attributes", () => Write($"{label} attributes={File.GetAttributes(path)}"));
        Inspect($"{label} ACL", () =>
        {
            var acl = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access);
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                Write($"{label} ACL identity={rule.IdentityReference} rights={rule.FileSystemRights} type={rule.AccessControlType} inherited={rule.IsInherited} inheritance={rule.InheritanceFlags} propagation={rule.PropagationFlags}");
        });
        var probe = Path.Combine(path, $"b3-probe-{Guid.NewGuid():N}.txt");
        var created = false;
        Inspect($"{label} write", () =>
        {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.WriteByte(1);
            }
            Write($"{label} write=ok");
        });
        if (created) Inspect($"{label} cleanup", () => File.Delete(probe));
    }

    private static void ReadToken(SafeAccessTokenHandle token, int kind, string label, Func<IntPtr, string> read) =>
        Inspect(label, () =>
        {
            const int insufficientBuffer = 122;
            if (GetTokenInformation(token, kind, IntPtr.Zero, 0, out var size) ||
                Marshal.GetLastWin32Error() != insufficientBuffer || size <= 0)
            {
                Write($"{label} unavailable win32={Marshal.GetLastWin32Error()}");
                return;
            }

            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetTokenInformation(token, kind, buffer, size, out _))
                    Write($"{label}={read(buffer)}");
                else
                    Write($"{label} unavailable win32={Marshal.GetLastWin32Error()}");
            }
            finally { Marshal.FreeHGlobal(buffer); }
        });

    private static string ReadSid(IntPtr buffer) => new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;

    private static string ReadGroups(IntPtr buffer)
    {
        var count = Marshal.ReadInt32(buffer);
        var entryOffset = Marshal.OffsetOf<TokenGroups>(nameof(TokenGroups.First)).ToInt32();
        var entrySize = Marshal.SizeOf<SidAndAttributes>();
        var sids = new List<string>(count);
        for (var i = 0; i < count; i++)
            sids.Add(ReadSid(IntPtr.Add(buffer, entryOffset + i * entrySize)));
        return $"count={count} sids=[{string.Join(", ", sids)}]";
    }

    private static void Inspect(string label, Action inspect)
    {
        try { inspect(); }
        catch (Exception error) { Write($"{label} failed type={error.GetType().FullName} hr=0x{error.HResult:X8}"); }
    }

    private static void Write(string message) => B3RuntimeDiagnostics.WriteToken(message);

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenGroups
    {
        public uint Count;
        public SidAndAttributes First;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        IntPtr information, int informationLength, out int returnLength);
}
#endif
