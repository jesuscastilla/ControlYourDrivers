using ControlYourDrivers.Core.Models;

namespace ControlYourDrivers.Core.Matching;

public static class DeviceSpecialClassifier
{
    public const string FirmwareClassGuid = "{f2e7dd72-6468-4e36-b6f1-6488f42c1b52}";
    public const string DisplayClassGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";

    public const string NvidiaSupportUrl = "https://www.nvidia.com/Download/index.aspx";
    public const string AmdSupportUrl = "https://www.amd.com/en/support";
    public const string IntelSupportUrl = "https://www.intel.com/content/www/us/en/download-center/home.html";

    public static void Classify(HardwareDevice device)
    {
        // 1. UEFI Firmware / BIOS capsule detection
        var isFirmwareClass = string.Equals(device.DeviceClass, "Firmware", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(device.ClassGuid, FirmwareClassGuid, StringComparison.OrdinalIgnoreCase);
        var hasUefiId = device.HardwareIds.Any(h => h.StartsWith("UEFI\\", StringComparison.OrdinalIgnoreCase));
        device.IsFirmwareCapsule = isFirmwareClass || hasUefiId;

        // 2. Dedicated / primary GPU vendor detection
        var isDisplay = string.Equals(device.DeviceClass, "Display", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(device.ClassGuid, DisplayClassGuid, StringComparison.OrdinalIgnoreCase);

        if (isDisplay)
        {
            var vendor = HardwareIdNormalizer.ExtractVendorId(device.HardwareIds);
            switch (vendor)
            {
                case "10DE":
                    device.IsDedicatedGpu = true;
                    device.GpuVendorName = "NVIDIA";
                    device.GpuVendorSupportUrl = NvidiaSupportUrl;
                    break;
                case "1002":
                    device.IsDedicatedGpu = true;
                    device.GpuVendorName = "AMD";
                    device.GpuVendorSupportUrl = AmdSupportUrl;
                    break;
                case "8086":
                    // Mark Intel Arc / discrete or Xe graphics with official Intel link
                    var name = device.FriendlyName ?? string.Empty;
                    if (name.Contains("Arc", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Discrete", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Graphics", StringComparison.OrdinalIgnoreCase))
                    {
                        device.IsDedicatedGpu = name.Contains("Arc", StringComparison.OrdinalIgnoreCase);
                        device.GpuVendorName = "Intel";
                        device.GpuVendorSupportUrl = IntelSupportUrl;
                    }
                    break;
            }
        }
    }
}
