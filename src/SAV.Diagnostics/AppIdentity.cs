namespace SAV.Diagnostics;

/// <summary>
/// The names that tie a running SAV to one installation: its data folder,
/// single-instance mutex, activation message and uninstall registry key.
///
/// <para>One place, so that an isolated TEST build (MSBuild property
/// <c>SavTestIdentity=true</c>, which defines <c>SAV_TEST_IDENTITY</c>) can
/// carry different names throughout and never read or write a real
/// installation's data, registry keys or mutex. Release builds never set it;
/// <c>tools\package.ps1</c> refuses to package a test-identity build.</para>
/// </summary>
public static class AppIdentity
{
#if SAV_TEST_IDENTITY
    public const string ShortName = "SteamAccountVaultUpdateTest";
    public const bool IsTestBuild = true;
#else
    public const string ShortName = "SteamAccountVault";
    public const bool IsTestBuild = false;
#endif

    public static string DataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ShortName);

    public const string MutexName = @"Local\" + ShortName + ".SingleInstance";
    public const string ActivateMessage = ShortName + ".Activate";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + ShortName;
}
