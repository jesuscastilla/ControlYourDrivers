namespace ControlYourDrivers.Core.Models;

public enum AppThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

public sealed class AppSettings
{
    public string Language { get; set; } = "es-ES";
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;

    // 8 Index Ecosystems / Providers
    public bool EnableWindowsUpdateProvider { get; set; } = true;
    public bool EnableMicrosoftCatalogProvider { get; set; } = true;
    public bool EnableSdioProvider { get; set; } = true;
    public bool AutoDownloadSdioIndexesOnStartup { get; set; } = true;
    public bool EnableIntelDsaProvider { get; set; } = true;
    public bool EnableNvidiaOfficialProvider { get; set; } = true;
    public bool EnableOemCatalogProvider { get; set; } = true;
    public bool EnableLocalAndCustomIndexProvider { get; set; } = true;

    // Storage & Cache
    public bool DeleteTempPackagesAfterInstall { get; set; } = true;
    public bool KeepOfflineCache { get; set; } = false;

    // Safety
    public bool CreateRestorePointBeforeInstall { get; set; } = true;
    public bool BackupDriversBeforeInstall { get; set; } = true;
    public bool ShowFirmwareUpdates { get; set; } = true;

    // Paths & Custom Feeds
    public string CustomSdioFolderPath { get; set; } = string.Empty;
    public List<string> LocalDriverFolders { get; set; } = [];
    public List<string> CustomJsonIndexUrls { get; set; } = [];

    // SDIO download configuration (overridable; SHA-256 verified)
    public string SdioDownloadUrl { get; set; } = "https://www.glenn.delahoy.com/downloads/sdio/SDIO_2.0.10.898.zip";
    public string SdioExpectedSha256 { get; set; } = "a1b8a52c453be538457b9d3b74deefc5eda22943e8b19c62a610e60ac8cef6b1";
    public string SdioTorrentUrl { get; set; } = "https://www.glenn.delahoy.com/downloads/sdio/SDIO_Update.torrent";
    public string SdioWebSeedBaseUrl { get; set; } = "https://www.glenn.delahoy.com/downloads/sdio/webseed/SDIO_Update";

    // App Updates (0% telemetry)
    public string GitHubRepository { get; set; } = "jesuscastilla/ControlYourDrivers";

    // Programs & UWP Apps (WinGet / Microsoft Store)
    public bool WingetIncludeUnknown { get; set; } = false;
    public bool WingetIncludePinned { get; set; } = false;
}

public sealed class CustomJsonIndexDocument
{
    public int SchemaVersion { get; set; } = 1;
    public string IndexName { get; set; } = string.Empty;
    public List<CustomJsonIndexEntry> Drivers { get; set; } = [];
}

public sealed class CustomJsonIndexEntry
{
    public List<string> HardwareIds { get; set; } = [];
    public string Architecture { get; set; } = "x64"; // "x64" | "arm64" | "any"
    public string Version { get; set; } = string.Empty;
    public string? DriverDate { get; set; } // yyyy-MM-dd
    public string Title { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public bool IsWhql { get; set; }
    public string DownloadUrl { get; set; } = string.Empty;
    public string? Sha256 { get; set; }
    public long? SizeBytes { get; set; }
}
