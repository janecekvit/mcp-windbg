using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DumpAnalysisService.Infrastructure.Detection;

/// <summary>
/// Finds package folders with the Win32 package query functions. They work without administrator
/// rights, while Windows refuses to list C:\Program Files\WindowsApps then.
/// </summary>
public class InstalledPackageLookup : IInstalledPackageLookup
{
    private const int ERROR_SUCCESS = 0;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private readonly ILogger<InstalledPackageLookup> _logger;

    public InstalledPackageLookup(ILogger<InstalledPackageLookup> logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<string> GetPackageFolders(string packageFamilyName)
    {
        // GetPackagePathByFullName exists since Windows 8.1 / Windows Server 2012 R2.
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 3))
        {
            _logger.LogWarning("Installed package {PackageFamilyName} not looked up: it needs Windows 8.1 or newer", packageFamilyName);
            return [];
        }

        try
        {
            return _GetPackageFullNames(packageFamilyName).Select(_GetPackageFolder).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lookup of the installed package {PackageFamilyName} failed", packageFamilyName);
            return [];
        }
    }

    [SupportedOSPlatform("windows6.3")]
    private static string[] _GetPackageFullNames(string packageFamilyName)
    {
        uint packageCount = 0;
        uint bufferLength = 0;
        var result = NativeMethods.GetPackagesByPackageFamily(packageFamilyName, ref packageCount, null, ref bufferLength, IntPtr.Zero);
        if (result == ERROR_SUCCESS)
            return [];
        if (result != ERROR_INSUFFICIENT_BUFFER)
            throw new Win32Exception(result);

        // Unmanaged memory: the returned pointers point into the buffer, so it must not move.
        var buffer = Marshal.AllocHGlobal(checked((int)bufferLength * sizeof(char)));
        try
        {
            var packageFullNames = new IntPtr[packageCount];
            result = NativeMethods.GetPackagesByPackageFamily(packageFamilyName, ref packageCount, packageFullNames, ref bufferLength, buffer);
            if (result != ERROR_SUCCESS)
                throw new Win32Exception(result);

            return packageFullNames.Take((int)packageCount).Select(name => Marshal.PtrToStringUni(name)!).ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [SupportedOSPlatform("windows6.3")]
    private static string _GetPackageFolder(string packageFullName)
    {
        uint pathLength = 0;
        var result = NativeMethods.GetPackagePathByFullName(packageFullName, ref pathLength, null);
        if (result != ERROR_INSUFFICIENT_BUFFER)
            throw new Win32Exception(result);

        var path = new char[pathLength];
        result = NativeMethods.GetPackagePathByFullName(packageFullName, ref pathLength, path);
        if (result != ERROR_SUCCESS)
            throw new Win32Exception(result);

        return new string(path).TrimEnd('\0');
    }

    private static class NativeMethods
    {
        // DllImport rather than LibraryImport: the generated marshalling would need AllowUnsafeBlocks.
        // Both functions return the error code themselves, so SetLastError stays off.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int GetPackagesByPackageFamily(
            string packageFamilyName, ref uint count, [Out] IntPtr[]? packageFullNames, ref uint bufferLength, IntPtr buffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int GetPackagePathByFullName(string packageFullName, ref uint pathLength, [Out] char[]? path);
    }
}
