using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MmfWinBridge
{
    /// <summary>
    /// Exports a redacted diagnostics ZIP bundle (summary.json, config.ini,
    /// trailing 256 KiB of logs, and profiles/*.ini) using .NET 4.8 built-in
    /// System.IO.Compression with atomic temp-file write + replace.
    /// Pure C# 5.0 / .NET Framework 4.8.
    /// </summary>
    public static class DiagnosticsExporter
    {
        public const int MaxLogTailBytes = 256 * 1024;

        private static readonly string[] KnownLogNames = new string[]
        {
            "scroll_debug.log",
            "bridge_live.log",
            "updater.log",
            "install.log"
        };

        public static string DefaultZipFileName()
        {
            return "MMF-Diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip";
        }

        public static bool ExportToZip(
            string zipPath,
            string appVersion,
            string configPath,
            string profilesDir,
            string logsDir,
            DriverSetupStatus driverStatus,
            TelemetryStats telemetryStats,
            string activeProfile,
            out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(zipPath))
            {
                error = "Destination zip path cannot be empty.";
                return false;
            }

            string fullZipPath;
            try
            {
                fullZipPath = Path.GetFullPath(zipPath);
            }
            catch (Exception ex)
            {
                error = "Invalid destination zip path: " + ex.Message;
                return false;
            }

            string parentDir = Path.GetDirectoryName(fullZipPath);
            string tempZipPath = fullZipPath + ".tmp." + Guid.NewGuid().ToString("N");

            try
            {
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                using (FileStream fs = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Create, false, Encoding.UTF8))
                {
                    // 1. summary.json
                    string summaryJson = BuildSummaryJson(appVersion, driverStatus, telemetryStats, activeProfile);
                    WriteTextEntry(archive, "summary.json", summaryJson);

                    // 2. config.ini (redacted)
                    if (!string.IsNullOrEmpty(configPath) && File.Exists(configPath))
                    {
                        string rawCfg = ReadTextShared(configPath, 1024 * 1024);
                        if (rawCfg != null)
                        {
                            WriteTextEntry(archive, "config.ini", TelemetryClient.Redact(rawCfg));
                        }
                    }

                    // 3. logs/ (trailing 256 KiB of each present log, redacted)
                    ExportLogs(archive, logsDir);

                    // 4. profiles/ (redacted copies of *.ini files)
                    ExportProfiles(archive, profilesDir);
                }

                AtomicReplaceFile(tempZipPath, fullZipPath);
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to export diagnostics zip: " + ex.Message;
                TryDeleteFile(tempZipPath);
                return false;
            }
        }

        private static string BuildSummaryJson(
            string appVersion,
            DriverSetupStatus driverStatus,
            TelemetryStats telemetryStats,
            string activeProfile)
        {
            Dictionary<string, object> summary = new Dictionary<string, object>();
            summary["generatedUtc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            summary["version"] = string.IsNullOrEmpty(appVersion) ? "0.1.0" : appVersion;
            summary["os"] = DetectOsVersionString();
            summary["arch"] = DriverSetupHelper.DetectIsArm64Host() ? "ARM64" : "x64";
            summary["processArch"] = Environment.Is64BitProcess ? "x64" : "x86";
            summary["installScope"] = (driverStatus != null && !string.IsNullOrEmpty(driverStatus.InstallScope))
                ? driverStatus.InstallScope
                : DriverSetupHelper.DetectInstallScope(AppDomain.CurrentDomain.BaseDirectory);
            summary["activeProfile"] = TelemetryClient.Redact(string.IsNullOrEmpty(activeProfile) ? "Default" : activeProfile);

            if (driverStatus != null)
            {
                Dictionary<string, object> d = driverStatus.ToDictionary();
                List<string> dKeys = new List<string>(d.Keys);
                for (int i = 0; i < dKeys.Count; i++)
                {
                    string key = dKeys[i];
                    string strVal = d[key] as string;
                    if (strVal != null)
                    {
                        d[key] = TelemetryClient.Redact(strVal);
                    }
                }
                summary["driverStatus"] = d;
            }
            else
            {
                summary["driverStatus"] = null;
            }

            if (telemetryStats != null)
            {
                Dictionary<string, object> t = telemetryStats.ToDictionary();
                t["lastError"] = TelemetryClient.Redact(telemetryStats.LastError ?? "");
                summary["telemetryStats"] = t;
            }
            else
            {
                summary["telemetryStats"] = null;
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            return PrettyPrintJson(serializer.Serialize(summary));
        }

        private static void ExportLogs(ZipArchive archive, string logsDir)
        {
            HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(logsDir) && Directory.Exists(logsDir))
            {
                for (int i = 0; i < KnownLogNames.Length; i++)
                {
                    string name = KnownLogNames[i];
                    string full = Path.Combine(logsDir, name);
                    if (File.Exists(full))
                    {
                        string content = ReadTailTextShared(full, MaxLogTailBytes);
                        if (content != null)
                        {
                            WriteTextEntry(archive, "logs/" + name, TelemetryClient.Redact(content));
                            added.Add(name);
                        }
                    }
                }
            }

            // Fallback lookup in %TEMP% for updater/installer logs if not already in logsDir.
            string tempDir = "";
            try { tempDir = Path.GetTempPath(); }
            catch (Exception) { tempDir = ""; }

            if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
            {
                TryAddFallbackLog(archive, added, "updater.log", Path.Combine(tempDir, "mmf_updater.log"));
                TryAddFallbackLog(archive, added, "install.log", Path.Combine(tempDir, "mmf_setup.log"));
                TryAddFallbackLog(archive, added, "driver_install.log", Path.Combine(tempDir, "mmf_driver_install.log"));
                TryAddFallbackLog(archive, added, "usbip_driver_install.log", Path.Combine(tempDir, "mmf_usbip_driver_install.log"));
            }
        }

        private static void TryAddFallbackLog(ZipArchive archive, HashSet<string> added, string entryName, string sourcePath)
        {
            if (added.Contains(entryName) || !File.Exists(sourcePath))
            {
                return;
            }
            string content = ReadTailTextShared(sourcePath, MaxLogTailBytes);
            if (content != null)
            {
                WriteTextEntry(archive, "logs/" + entryName, TelemetryClient.Redact(content));
                added.Add(entryName);
            }
        }

        private static void ExportProfiles(ZipArchive archive, string profilesDir)
        {
            if (string.IsNullOrEmpty(profilesDir) || !Directory.Exists(profilesDir))
            {
                return;
            }
            string[] files;
            try
            {
                files = Directory.GetFiles(profilesDir, "*.ini", SearchOption.TopDirectoryOnly);
            }
            catch (Exception)
            {
                return;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                string filePath = files[i];
                string fileName = Path.GetFileName(filePath);
                if (string.IsNullOrEmpty(fileName))
                {
                    continue;
                }
                string raw = ReadTextShared(filePath, 512 * 1024);
                if (raw != null)
                {
                    WriteTextEntry(archive, "profiles/" + fileName, TelemetryClient.Redact(raw));
                }
            }
        }

        private static void WriteTextEntry(ZipArchive archive, string entryPath, string text)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
            using (Stream s = entry.Open())
            using (StreamWriter w = new StreamWriter(s, new UTF8Encoding(false)))
            {
                w.Write(text ?? "");
            }
        }

        private static string ReadTextShared(string path, int maxBytes)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    int toRead = len > maxBytes ? maxBytes : (int)len;
                    byte[] buf = new byte[toRead];
                    int offset = 0;
                    while (offset < toRead)
                    {
                        int n = fs.Read(buf, offset, toRead - offset);
                        if (n <= 0)
                        {
                            break;
                        }
                        offset += n;
                    }
                    string text = Encoding.UTF8.GetString(buf, 0, offset);
                    if (len > maxBytes)
                    {
                        text = text + "\r\n[truncated at " + maxBytes + " bytes]\r\n";
                    }
                    return text;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string ReadTailTextShared(string path, int maxTailBytes)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    bool truncated = false;
                    int toRead;
                    if (len > maxTailBytes)
                    {
                        fs.Seek(len - maxTailBytes, SeekOrigin.Begin);
                        toRead = maxTailBytes;
                        truncated = true;
                    }
                    else
                    {
                        toRead = (int)len;
                    }

                    byte[] buf = new byte[toRead];
                    int offset = 0;
                    while (offset < toRead)
                    {
                        int n = fs.Read(buf, offset, toRead - offset);
                        if (n <= 0)
                        {
                            break;
                        }
                        offset += n;
                    }

                    string text = Encoding.UTF8.GetString(buf, 0, offset);
                    if (truncated)
                    {
                        int firstNl = text.IndexOf('\n');
                        if (firstNl >= 0 && firstNl < 512)
                        {
                            text = text.Substring(firstNl + 1);
                        }
                        text = "[truncated to trailing " + (maxTailBytes / 1024) + " KiB]\r\n" + text;
                    }
                    return text;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void AtomicReplaceFile(string tempPath, string destPath)
        {
            if (File.Exists(destPath))
            {
                string backupPath = destPath + ".bak." + Guid.NewGuid().ToString("N");
                try
                {
                    File.Replace(tempPath, destPath, backupPath, true);
                    TryDeleteFile(backupPath);
                }
                catch (Exception)
                {
                    TryDeleteFile(backupPath);
                    File.Delete(destPath);
                    File.Move(tempPath, destPath);
                }
            }
            else
            {
                File.Move(tempPath, destPath);
            }
        }

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
            }
        }

        private static string DetectOsVersionString()
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey cv = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false))
                {
                    if (cv != null)
                    {
                        object prod = cv.GetValue("ProductName");
                        object build = cv.GetValue("CurrentBuildNumber");
                        object ubr = cv.GetValue("UBR");
                        string prodStr = prod != null ? prod.ToString() : "Windows";
                        string buildStr = build != null ? build.ToString() : "";
                        string ubrStr = ubr != null ? ("." + ubr.ToString()) : "";
                        if (!string.IsNullOrEmpty(buildStr))
                        {
                            return prodStr + " (Build " + buildStr + ubrStr + ")";
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return Environment.OSVersion.VersionString;
        }

        private static string PrettyPrintJson(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return "{}";
            }
            StringBuilder sb = new StringBuilder(json.Length + 256);
            int indent = 0;
            bool inString = false;
            bool escaped = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (inString)
                {
                    sb.Append(ch);
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        escaped = true;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                    sb.Append(ch);
                }
                else if (ch == '{' || ch == '[')
                {
                    sb.Append(ch);
                    indent++;
                    sb.Append("\r\n");
                    AppendIndent(sb, indent);
                }
                else if (ch == '}' || ch == ']')
                {
                    indent--;
                    if (indent < 0) indent = 0;
                    sb.Append("\r\n");
                    AppendIndent(sb, indent);
                    sb.Append(ch);
                }
                else if (ch == ',')
                {
                    sb.Append(ch);
                    sb.Append("\r\n");
                    AppendIndent(sb, indent);
                }
                else if (ch == ':')
                {
                    sb.Append(": ");
                }
                else if (!char.IsWhiteSpace(ch))
                {
                    sb.Append(ch);
                }
            }
            sb.Append("\r\n");
            return sb.ToString();
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++)
            {
                sb.Append("  ");
            }
        }
    }
}
