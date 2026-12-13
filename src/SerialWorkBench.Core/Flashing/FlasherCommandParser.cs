using System.Text.RegularExpressions;

namespace SerialWorkBench.Core.Flashing;

public sealed record FlasherMatch(
    string ToolName,
    string? TargetPortName)
{
    public bool TargetsAllPorts => string.IsNullOrWhiteSpace(TargetPortName);
}

/// <summary>
/// Parses process executable names and command lines to identify active serial firmware flashers
/// (ESP32/ESP8266, ATmel/AVR, STM32 UART, PlatformIO, Arduino CLI, ESP-IDF, SAMD/RP2040)
/// while explicitly ignoring non-COM hardware programmers such as ST-LINK SWD and AVRISP mkII ISP.
/// </summary>
public static partial class FlasherCommandParser
{
    private static readonly HashSet<string> CandidateExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "pio.exe",
        "platformio.exe",
        "python.exe",
        "python3.exe",
        "pythonw.exe",
        "esptool.exe",
        "avrdude.exe",
        "stm32flash.exe",
        "stm32_programmer_cli.exe",
        "arduino-cli.exe",
        "bossac.exe"
    };

    /// <summary>
    /// Fast O(1) pre-filter on executable filename before reading any process command line.
    /// </summary>
    public static bool IsCandidateExecutable(string? executableName)
    {
        if (string.IsNullOrWhiteSpace(executableName))
        {
            return false;
        }

        var fileName = Path.GetFileName(executableName.Trim());
        return CandidateExecutables.Contains(fileName);
    }

    /// <summary>
    /// Inspects an executable name and command line. Returns a <see cref="FlasherMatch"/> if a serial
    /// COM port should be temporarily released, or null if the process is unrelated or uses a non-COM programmer.
    /// </summary>
    public static FlasherMatch? TryParse(string? executableName, string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(executableName) || string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var exe = Path.GetFileName(executableName.Trim()).ToLowerInvariant();
        var cmd = commandLine.Trim();

        // 1. esptool (standalone exe or python -m esptool / esptool.py)
        if (exe == "esptool.exe" || (IsPython(exe) && EsptoolScriptRegex().IsMatch(cmd)))
        {
            if (HelpOrVersionOnlyRegex().IsMatch(cmd))
            {
                return null;
            }

            var port = ExtractComPort(cmd);
            return new FlasherMatch("esptool", port);
        }

        // 2. PlatformIO upload (pio.exe / platformio.exe / python -m platformio)
        if (exe is "pio.exe" or "platformio.exe" || (IsPython(exe) && PlatformIoScriptRegex().IsMatch(cmd)))
        {
            if (!PlatformIoUploadIntentRegex().IsMatch(cmd))
            {
                return null;
            }

            var port = ExtractComPort(cmd);
            return new FlasherMatch("PlatformIO", port);
        }

        // 3. avrdude (ATmel/AVR) — release COMx for serial bootloaders, skip USB/ISP programmers (AVRISP mkII, USBasp, etc.)
        if (exe == "avrdude.exe")
        {
            var port = ExtractComPort(cmd);
            if (!string.IsNullOrEmpty(port))
            {
                return new FlasherMatch("avrdude", port);
            }

            // No COM port -> likely -P usb (AVRISP mkII / USBasp / Atmel-ICE); do not interrupt serial monitors
            return null;
        }

        // 4. STM32_Programmer_CLI — release COMx for UART bootloader, skip SWD/JTAG/USB DFU
        if (exe == "stm32_programmer_cli.exe")
        {
            var port = ExtractComPort(cmd);
            if (!string.IsNullOrEmpty(port))
            {
                return new FlasherMatch("STM32CubeProgrammer", port);
            }

            // port=SWD / port=USB / ST-LINK SWD does not touch VCP COM ports
            return null;
        }

        // 5. stm32flash (always UART bootloader)
        if (exe == "stm32flash.exe")
        {
            var port = ExtractComPort(cmd);
            return new FlasherMatch("stm32flash", port);
        }

        // 6. Arduino CLI upload
        if (exe == "arduino-cli.exe")
        {
            if (!StandaloneUploadWordRegex().IsMatch(cmd))
            {
                return null;
            }

            var port = ExtractComPort(cmd);
            return new FlasherMatch("arduino-cli", port);
        }

        // 7. ESP-IDF (python idf.py flash / app-flash)
        if (IsPython(exe) && IdfPyScriptRegex().IsMatch(cmd))
        {
            if (!IdfFlashIntentRegex().IsMatch(cmd))
            {
                return null;
            }

            var port = ExtractComPort(cmd);
            return new FlasherMatch("ESP-IDF", port);
        }

        // 8. bossac (SAMD / Arduino Due / Zero)
        if (exe == "bossac.exe")
        {
            var port = ExtractComPort(cmd);
            return new FlasherMatch("bossac", port);
        }

        return null;
    }

    /// <summary>
    /// Extracts a normalized COM port name (e.g. "COM16") from flasher arguments, supporting
    /// flags like --upload-port, --port, -p, -P, port=COMx, and Windows \\.\COMx paths.
    /// </summary>
    public static string? ExtractComPort(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var flagMatch = FlaggedComPortRegex().Match(commandLine);
        if (flagMatch.Success)
        {
            return "COM" + flagMatch.Groups["num"].Value;
        }

        var bareMatch = BareComPortRegex().Match(commandLine);
        if (bareMatch.Success)
        {
            return "COM" + bareMatch.Groups["num"].Value;
        }

        return null;
    }

    private static bool IsPython(string exe) => exe is "python.exe" or "python3.exe" or "pythonw.exe";

    [GeneratedRegex(@"(?:^|[\s""'\\/])esptool(?:\.py)?(?:[\s""']|$)", RegexOptions.IgnoreCase)]
    private static partial Regex EsptoolScriptRegex();

    [GeneratedRegex(@"(?:^|[\s""'\\/])(?:platformio|pio)(?:\.py)?(?:[\s""']|$)", RegexOptions.IgnoreCase)]
    private static partial Regex PlatformIoScriptRegex();

    [GeneratedRegex(@"(?:(?:-t|--target)\s*=?\s*|\s)(?:upload|uploadfs|program)(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex PlatformIoUploadIntentRegex();

    [GeneratedRegex(@"(?:^|[\s""'\\/])idf\.py(?:[\s""']|$)", RegexOptions.IgnoreCase)]
    private static partial Regex IdfPyScriptRegex();

    [GeneratedRegex(@"(?:^|\s)(?:flash|app-flash|bootloader-flash|partition-table-flash)(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex IdfFlashIntentRegex();

    [GeneratedRegex(@"(?:^|\s)upload(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex StandaloneUploadWordRegex();

    [GeneratedRegex(@"(?:^|\s)(?:--help|-h|--version|version)(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HelpOrVersionOnlyRegex();

    [GeneratedRegex(@"(?:--upload-port|--port|-p|-P|port)\s*(?:=|\s)\s*[""']?(?:\\\\\.\\)?COM(?<num>\d+)[""']?(?=\s|$|,|;)", RegexOptions.IgnoreCase)]
    private static partial Regex FlaggedComPortRegex();

    [GeneratedRegex(@"(?:^|[\s""'=])(?:\\\\\.\\)?COM(?<num>\d+)(?=[""'\s,;:)]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex BareComPortRegex();
}
