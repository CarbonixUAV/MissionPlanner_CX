using System.Collections.Generic;
using Newtonsoft.Json;

namespace Carbonix.Edge
{
    /// <summary>
    /// The body of carbonix-edge's <c>GET /v1/os</c>. That API is a frozen contract, so
    /// fields are read as it sends them; every one may be missing or null.
    /// </summary>
    public class EdgeOsInfo
    {
        [JsonProperty("hostname")] public string Hostname;
        [JsonProperty("uptime_sec")] public long? UptimeSec;
        [JsonProperty("cpu_percent")] public double? CpuPercent;

        /// <summary>Null on hardware without a sensor: unknown, not cold.</summary>
        [JsonProperty("temperature_c")] public double? TemperatureC;

        [JsonProperty("memory_percent")] public double? MemoryPercent;
        [JsonProperty("memory_used_mb")] public double? MemoryUsedMb;
        [JsonProperty("memory_total_mb")] public double? MemoryTotalMb;
        [JsonProperty("disk_percent")] public double? DiskPercent;
        [JsonProperty("disk_used_gb")] public double? DiskUsedGb;
        [JsonProperty("disk_root_total_gb")] public double? DiskTotalGb;
        [JsonProperty("net_default_gateway")] public string NetDefaultGateway;
        [JsonProperty("net_internet")] public int? NetInternet;
        [JsonProperty("net_ip")] public string NetIp;
    }

    public enum EdgeLevel
    {
        Unknown,
        Ok,
        Caution,
        Warning,
    }

    /// <summary>
    /// Limits for the CX Edge readings, the same as edge-console's, shared by the
    /// top-bar colours and the CAS alerts.
    /// </summary>
    public static class EdgeLimits
    {
        public const double TempCaution = 75;
        public const double TempWarning = 85;

        // Percent of the disk used
        public const double DiskCaution = 85;
        public const double DiskWarning = 95;

        public static EdgeLevel Temperature(double? celsius)
        {
            if (celsius == null) return EdgeLevel.Unknown;
            if (celsius >= TempWarning) return EdgeLevel.Warning;
            if (celsius >= TempCaution) return EdgeLevel.Caution;
            return EdgeLevel.Ok;
        }

        public static EdgeLevel Disk(double? percentUsed)
        {
            if (percentUsed == null) return EdgeLevel.Unknown;
            if (percentUsed >= DiskWarning) return EdgeLevel.Warning;
            if (percentUsed >= DiskCaution) return EdgeLevel.Caution;
            return EdgeLevel.Ok;
        }

        /// <summary>
        /// Which uplink the RPi is using, from its default gateway; null when it has no internet.
        /// </summary>
        public static string Uplink(EdgeOsInfo os, IDictionary<string, string> uplinkNames)
        {
            if (os?.NetInternet != 1) return null;
            var gw = os.NetDefaultGateway;
            if (string.IsNullOrEmpty(gw)) return "Internet";
            return uplinkNames != null && uplinkNames.TryGetValue(gw, out var name) ? name : gw;
        }
    }
}
