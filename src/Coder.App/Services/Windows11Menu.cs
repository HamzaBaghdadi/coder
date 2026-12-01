using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Coder.App.Services;

/// <summary>Registering or removing Windows 11's menu entry failed; the message says why.</summary>
public sealed class Windows11MenuException(string message) : Exception(message);

/// <summary>
/// "Open with Semi Coder" in Windows 11's first right-click menu. Windows only shows commands there from apps
/// with a package identity, so Coder registers a small package "with external location" (as VS Code does):
/// a manifest that points at Coder's own folder and declares the menu command, served by Coder.exe itself
/// (<see cref="ExplorerMenuServer"/>). An unsigned package can only be registered with Developer Mode on.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Windows11Menu
{
    public const string PackageName = "Coder.ExplorerMenu";
    public const string CommandClassId = "6F1B3C8A-4E2D-4B7A-9C55-2D7E8A0F4C31";
    private const string LogoFile = "coder-logo.png";

    private readonly string _exe;
    private readonly string _manifestFolder;

    /// <param name="exe">Coder.exe; its folder is the package's external location.</param>
    /// <param name="dataFolder">Where the manifest is written (…\Coder\menu).</param>
    public Windows11Menu(string exe, string dataFolder)
    {
        _exe = exe;
        _manifestFolder = Path.Combine(dataFolder, "menu");
    }

    /// <summary>Windows 11 with Developer Mode (an unsigned package needs it) and the logo next to Coder.exe.</summary>
    public bool IsSupported =>
        Environment.OSVersion.Version.Build >= 22000
        && DeveloperMode
        && File.Exists(Path.Combine(Path.GetDirectoryName(_exe)!, LogoFile));

    public static bool DeveloperMode
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock");
            return key?.GetValue("AllowDevelopmentWithoutDevLicense") is int value && value != 0;
        }
    }

    /// <summary>Registered for this user (the package's repository key, read without starting PowerShell).</summary>
    public bool IsRegistered => RegisteredFolder is not null;

    /// <summary>Registered, and for this Coder (not another copy, such as a development build).</summary>
    public bool IsRegisteredHere =>
        RegisteredFolder is { } folder
        && string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.GetDirectoryName(_exe), StringComparison.OrdinalIgnoreCase);

    /// <summary>The Coder folder the registered package points at, or null when it isn't registered.</summary>
    private static string? RegisteredFolder
    {
        get
        {
            using var packages = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (packages?.GetSubKeyNames().FirstOrDefault(name => name.StartsWith(PackageName + "_", StringComparison.OrdinalIgnoreCase)) is not { } name)
            {
                return null;
            }

            using var package = packages.OpenSubKey(name);
            return package?.GetValue("PackageRootFolder") as string ?? string.Empty;
        }
    }

    /// <summary>Writes the manifest and registers it for this Coder (replacing a registration for another copy).</summary>
    public void Register()
    {
        if (IsRegistered && !IsRegisteredHere)
        {
            Unregister(); // the same package can't point at two folders
        }

        Directory.CreateDirectory(_manifestFolder);
        var manifest = Path.Combine(_manifestFolder, "AppxManifest.xml");
        File.WriteAllText(manifest, Manifest(Path.GetFileName(_exe)));
        var external = Path.GetDirectoryName(_exe)!;
        RunPowerShell($"Add-AppxPackage -Register '{Quote(manifest)}' -ExternalLocation '{Quote(external)}' -ForceApplicationShutdown");
    }

    public void Unregister() =>
        RunPowerShell($"Get-AppxPackage -Name '{PackageName}' | Remove-AppxPackage");

    /// <summary>The package: no app list entry, just the menu command and the COM server behind it.</summary>
    internal static string Manifest(string exeName) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Package
          xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
          xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
          xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10"
          xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
          xmlns:desktop4="http://schemas.microsoft.com/appx/manifest/desktop/windows10/4"
          xmlns:desktop5="http://schemas.microsoft.com/appx/manifest/desktop/windows10/5"
          xmlns:desktop6="http://schemas.microsoft.com/appx/manifest/desktop/windows10/6"
          xmlns:com="http://schemas.microsoft.com/appx/manifest/com/windows10"
          IgnorableNamespaces="uap uap10 rescap desktop4 desktop5 desktop6 com">
          <Identity Name="{PackageName}" Publisher="CN=Coder" Version="1.0.0.0" ProcessorArchitecture="neutral" />
          <Properties>
            <DisplayName>Coder</DisplayName>
            <PublisherDisplayName>Coder</PublisherDisplayName>
            <Logo>{LogoFile}</Logo>
            <uap10:AllowExternalContent>true</uap10:AllowExternalContent>
            <desktop6:RegistryWriteVirtualization>disabled</desktop6:RegistryWriteVirtualization>
            <desktop6:FileSystemWriteVirtualization>disabled</desktop6:FileSystemWriteVirtualization>
          </Properties>
          <Resources>
            <Resource Language="en-us" />
          </Resources>
          <Dependencies>
            <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
          </Dependencies>
          <Capabilities>
            <rescap:Capability Name="runFullTrust" />
            <rescap:Capability Name="unvirtualizedResources" />
          </Capabilities>
          <Applications>
            <Application Id="Coder" Executable="{exeName}" uap10:TrustLevel="mediumIL" uap10:RuntimeBehavior="win32App">
              <uap:VisualElements AppListEntry="none" DisplayName="Semi Coder" Description="Semi Coder" BackgroundColor="transparent"
                Square150x150Logo="{LogoFile}" Square44x44Logo="{LogoFile}" />
              <Extensions>
                <desktop4:Extension Category="windows.fileExplorerContextMenus">
                  <desktop4:FileExplorerContextMenus>
                    <desktop5:ItemType Type="Directory">
                      <desktop5:Verb Id="OpenWithCoder" Clsid="{CommandClassId}" />
                    </desktop5:ItemType>
                    <desktop5:ItemType Type="Directory\Background">
                      <desktop5:Verb Id="OpenWithCoder" Clsid="{CommandClassId}" />
                    </desktop5:ItemType>
                    <desktop5:ItemType Type="*">
                      <desktop5:Verb Id="OpenWithCoder" Clsid="{CommandClassId}" />
                    </desktop5:ItemType>
                  </desktop4:FileExplorerContextMenus>
                </desktop4:Extension>
                <com:Extension Category="windows.comServer">
                  <com:ComServer>
                    <com:ExeServer Executable="{exeName}" Arguments="{ExplorerMenuServer.Argument}" DisplayName="Semi Coder">
                      <com:Class Id="{CommandClassId}" />
                    </com:ExeServer>
                  </com:ComServer>
                </com:Extension>
              </Extensions>
            </Application>
          </Applications>
        </Package>
        """;

    private static string Quote(string path) => path.Replace("'", "''", StringComparison.Ordinal);

    private static void RunPowerShell(string script)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", $"$ErrorActionPreference = 'Stop'; {script}"])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new Windows11MenuException("PowerShell didn't start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(60_000))
        {
            process.Kill();
            throw new Windows11MenuException("Windows took too long to register the Windows 11 menu entry.");
        }

        _ = output.Result;
        if (process.ExitCode != 0)
        {
            var reason = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? $"exit code {process.ExitCode}";
            throw new Windows11MenuException($"The Windows 11 menu entry couldn't be registered: {reason}");
        }
    }
}
