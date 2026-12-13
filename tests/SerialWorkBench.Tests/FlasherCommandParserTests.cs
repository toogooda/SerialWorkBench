using SerialWorkBench.Core.Flashing;

namespace SerialWorkBench.Tests;

public sealed class FlasherCommandParserTests
{
    [Fact]
    public void TryParse_EsptoolWithPort_ReturnsTargetedLease()
    {
        var match = FlasherCommandParser.TryParse(
            "python.exe",
            @"C:\Users\USER\.platformio\penv\Scripts\python.exe C:\Users\USER\.platformio\packages\tool-esptoolpy\esptool.py --chip esp32 --port COM16 --baud 460800 write_flash 0x10000 firmware.bin");

        Assert.NotNull(match);
        Assert.Equal("esptool", match.ToolName);
        Assert.Equal("COM16", match.TargetPortName);
        Assert.False(match.TargetsAllPorts);
    }

    [Fact]
    public void TryParse_PlatformIoUploadWithPortAndWithoutPort_HandlesBoth()
    {
        var withPort = FlasherCommandParser.TryParse(
            "platformio.exe",
            @"C:\Users\USER\.platformio\penv\Scripts\platformio.exe run -t upload --upload-port COM17");
        Assert.NotNull(withPort);
        Assert.Equal("PlatformIO", withPort.ToolName);
        Assert.Equal("COM17", withPort.TargetPortName);

        var withoutPort = FlasherCommandParser.TryParse(
            "pio.exe",
            @"pio run --target upload");
        Assert.NotNull(withoutPort);
        Assert.Equal("PlatformIO", withoutPort.ToolName);
        Assert.True(withoutPort.TargetsAllPorts);

        // Compile-only 'pio run' must NOT trigger port release
        var compileOnly = FlasherCommandParser.TryParse("pio.exe", "pio run");
        Assert.Null(compileOnly);
    }

    [Fact]
    public void TryParse_Avrdude_TargetsComPortForSerialAndIgnoresAvrispMkiiUsb()
    {
        var serialAvr = FlasherCommandParser.TryParse(
            "avrdude.exe",
            @"avrdude -v -p atmega328p -c arduino -P \\.\COM7 -b 115200 -D -U flash:w:firmware.hex:i");
        Assert.NotNull(serialAvr);
        Assert.Equal("avrdude", serialAvr.ToolName);
        Assert.Equal("COM7", serialAvr.TargetPortName);

        // AVRISP mkII ISP uses USB directly — must NOT interrupt UART monitors!
        var ispAvr = FlasherCommandParser.TryParse(
            "avrdude.exe",
            @"avrdude -v -p atmega328p -c stk500v2 -P usb -B 10 -U flash:w:firmware.hex:i");
        Assert.Null(ispAvr);
    }

    [Fact]
    public void TryParse_Stm32Programmer_IgnoresSwdAndTargetsComUart()
    {
        var swd = FlasherCommandParser.TryParse(
            "STM32_Programmer_CLI.exe",
            @"STM32_Programmer_CLI.exe -c port=SWD -w firmware.bin 0x08000000 -v -rst");
        Assert.Null(swd);

        var uart = FlasherCommandParser.TryParse(
            "STM32_Programmer_CLI.exe",
            @"STM32_Programmer_CLI.exe -c port=COM15 br=115200 -w firmware.bin 0x08000000");
        Assert.NotNull(uart);
        Assert.Equal("STM32CubeProgrammer", uart.ToolName);
        Assert.Equal("COM15", uart.TargetPortName);
    }

    [Fact]
    public void TryParse_ArduinoCliAndEspIdf_ExtractComPort()
    {
        var arduino = FlasherCommandParser.TryParse(
            "arduino-cli.exe",
            @"arduino-cli upload -p COM9 --fqbn arduino:avr:uno sketch");
        Assert.NotNull(arduino);
        Assert.Equal("COM9", arduino.TargetPortName);

        var idf = FlasherCommandParser.TryParse(
            "python.exe",
            @"python idf.py -p COM12 flash");
        Assert.NotNull(idf);
        Assert.Equal("ESP-IDF", idf.ToolName);
        Assert.Equal("COM12", idf.TargetPortName);
    }

    [Fact]
    public void TryParse_UnrelatedPythonProcess_ReturnsNull()
    {
        var unrelated = FlasherCommandParser.TryParse(
            "python.exe",
            @"python.exe -m http.server 8000");
        Assert.Null(unrelated);
    }
}
