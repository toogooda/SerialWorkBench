using System.Text;
using SerialWorkBench.Core.Serial;

namespace SerialWorkBench.Tests;

public sealed class AutoBaudDetectionTests
{
    [Fact]
    public void AsciiBaudScorer_CleanLogsAndAnsiLogs_ScoreCleanAscii()
    {
        var loraLog = Encoding.ASCII.GetBytes("RouterID: 100, Routing: 1\r\n");
        var res1 = AsciiBaudScorer.EvaluateProbeSample(loraLog, framingErrorCount: 0, allowShortSample: false);
        Assert.Equal(BaudSampleVerdict.CleanAscii, res1.Verdict);

        var espAnsi = Encoding.ASCII.GetBytes("\x1B[0;32mI (120) wifi: connected\x1B[0m\r\n");
        var res2 = AsciiBaudScorer.EvaluateProbeSample(espAnsi, framingErrorCount: 0, allowShortSample: false);
        Assert.Equal(BaudSampleVerdict.CleanAscii, res2.Verdict);
    }

    [Fact]
    public void AsciiBaudScorer_GarbledBytesFramingErrorsAndRepeatedChars_FailCleanly()
    {
        var garbled = new byte[] { 0x00, 0xFE, 0x80, 0xFC, 0x00, 0xFF, 0xE0 };
        Assert.Equal(BaudSampleVerdict.Garbled, AsciiBaudScorer.EvaluateProbeSample(garbled, 0, false).Verdict);

        // Hardware framing error fast-fails even on printable bytes
        var clean = Encoding.ASCII.GetBytes("Hello World 1234567890\r\n");
        Assert.Equal(BaudSampleVerdict.Garbled, AsciiBaudScorer.EvaluateProbeSample(clean, framingErrorCount: 1, false).Verdict);

        // Single repeated character (e.g. wrong-baud 0x55/0x7E pattern) fails
        var repeated = Enumerable.Repeat((byte)'U', 32).ToArray();
        Assert.Equal(BaudSampleVerdict.Garbled, AsciiBaudScorer.EvaluateProbeSample(repeated, 0, false).Verdict);
    }

    [Fact]
    public void AutoBaudDetector_ProbesVerifiesFor3SecondsThenLocksAndReplaysFirstCleanBurst()
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero);
        var detector = new AutoBaudDetector(fallbackBaudRate: 115200);

        Assert.Equal(AutoBaudState.Probing, detector.State);
        Assert.Equal(115200, detector.CurrentBaudRate);

        // 1. Garbled bytes at 115200 -> held back, switches to candidate #2 (9600)
        var step1 = detector.OnBytesReceived([0x00, 0xFE, 0x80, 0xFC, 0xFF], t0);
        Assert.Null(step1.ForwardBytes);
        Assert.Equal(9600, step1.SwitchToBaudRate);
        Assert.Equal(AutoBaudState.Probing, detector.State);

        // 2. Clean ASCII arrives at 9600 -> enters Verifying and replays clean bytes immediately (not locked yet!)
        var cleanMsg = Encoding.ASCII.GetBytes("Sending Heartbeat seq=42\r\n");
        var step2 = detector.OnBytesReceived(cleanMsg, t0.AddMilliseconds(200));
        Assert.Equal(AutoBaudState.Verifying, detector.State);
        Assert.Equal(9600, step2.EnteredVerifyingBaudRate);
        Assert.Null(step2.LockedBaudRate);
        Assert.NotNull(step2.ForwardBytes);
        Assert.Equal("Sending Heartbeat seq=42\r\n", Encoding.ASCII.GetString(step2.ForwardBytes));

        // 3. Additional clean data at +1.5s -> forwarded live, still Verifying
        var cleanMsg2 = Encoding.ASCII.GetBytes("ACK ok rtt=18ms\r\n");
        var step3 = detector.OnBytesReceived(cleanMsg2, t0.AddMilliseconds(1700));
        Assert.Equal(AutoBaudState.Verifying, detector.State);
        Assert.Null(step3.LockedBaudRate);
        Assert.Equal("ACK ok rtt=18ms\r\n", Encoding.ASCII.GetString(step3.ForwardBytes!));

        // 4. Tick at +2.9s -> still Verifying
        var tickEarly = detector.OnTick(t0.AddMilliseconds(3100));
        Assert.Null(tickEarly.LockedBaudRate);
        Assert.Equal(AutoBaudState.Verifying, detector.State);

        // 5. Tick at +3.1s after verifying started -> LOCKS onto 9600!
        var tickLock = detector.OnTick(t0.AddMilliseconds(3300));
        Assert.Equal(AutoBaudState.Locked, detector.State);
        Assert.Equal(9600, tickLock.LockedBaudRate);
    }

    [Fact]
    public void AutoBaudDetector_EspRomBannerSwitchingToDifferentFirmwareBaud_UnlocksMidVerifyAndLocksTrueBaud()
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero);
        var detector = new AutoBaudDetector(fallbackBaudRate: 115200);

        // 1. ESP32 ROM prints clean ASCII at 115200 -> enters 3s Verifying
        var romBanner = Encoding.ASCII.GetBytes("ets Jul 29 2019 12:21:46 rst:0x1 (POWERON_RESET)\r\n");
        var s1 = detector.OnBytesReceived(romBanner, t0);
        Assert.Equal(AutoBaudState.Verifying, detector.State);
        Assert.Equal(115200, s1.EnteredVerifyingBaudRate);

        // 2. 400ms later, firmware calls Serial.begin(9600) -> garbled bytes arrive at 115200!
        var firmwareGarbageAt115200 = new byte[] { 0x00, 0xF8, 0x00, 0xFE, 0x80, 0xFF, 0xE0, 0x00 };
        var s2 = detector.OnBytesReceived(firmwareGarbageAt115200, t0.AddMilliseconds(400));
        Assert.True(s2.UnlockedFromVerifying);
        Assert.Null(s2.ForwardBytes);
        Assert.Equal(9600, s2.SwitchToBaudRate);
        Assert.Equal(AutoBaudState.Probing, detector.State);

        // 3. Now at 9600, firmware prints cleanly -> enters Verifying and locks after 3s!
        var fwClean = Encoding.ASCII.GetBytes("Firmware started at 9600 bps\r\n");
        var s3 = detector.OnBytesReceived(fwClean, t0.AddMilliseconds(700));
        Assert.Equal(AutoBaudState.Verifying, detector.State);
        Assert.Equal(9600, s3.EnteredVerifyingBaudRate);

        var lockStep = detector.OnTick(t0.AddMilliseconds(3800));
        Assert.Equal(AutoBaudState.Locked, detector.State);
        Assert.Equal(9600, lockStep.LockedBaudRate);
    }

    [Fact]
    public void AutoBaudDetector_Pass2Recovers115200AfterTransientBootNoise()
    {
        var t = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero);
        var detector = new AutoBaudDetector(fallbackBaudRate: 115200, candidates: [115200, 9600, 57600], maxPasses: 2);
        var noise = new byte[] { 0x00, 0xFF, 0xFE, 0x80, 0x00 };

        // Pass 1: all 3 fail (e.g. brief boot ROM burst) -> wraps around to Pass 2 candidate #1 (115200)
        Assert.Equal(9600, detector.OnBytesReceived(noise, t).SwitchToBaudRate);
        Assert.Equal(57600, detector.OnBytesReceived(noise, t.AddMilliseconds(50)).SwitchToBaudRate);
        var wrap = detector.OnBytesReceived(noise, t.AddMilliseconds(100));
        Assert.False(wrap.IsExhausted);
        Assert.Equal(115200, wrap.SwitchToBaudRate);

        // Pass 2: firmware now talking cleanly at 115200 -> verifies & locks!
        var clean = Encoding.ASCII.GetBytes("LoRa Gateway ready on 115200\r\n");
        var match = detector.OnBytesReceived(clean, t.AddMilliseconds(250));
        Assert.Equal(115200, match.EnteredVerifyingBaudRate);

        var locked = detector.OnTick(t.AddMilliseconds(3300));
        Assert.Equal(115200, locked.LockedBaudRate);
    }

    [Fact]
    public void AutoBaudDetector_BinaryStreamExhaustsAfter2PassesAndRevertsToFallback()
    {
        var t = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero);
        var detector = new AutoBaudDetector(fallbackBaudRate: 57600, candidates: [115200, 9600], maxPasses: 2);
        var binary = new byte[] { 0x00, 0xA5, 0xFF, 0xFE, 0x00, 0x99 };

        // 2 candidates x 2 passes = 4 failed attempts before exhaustion
        Assert.False(detector.OnBytesReceived(binary, t).IsExhausted);
        Assert.False(detector.OnBytesReceived(binary, t.AddMilliseconds(10)).IsExhausted);
        Assert.False(detector.OnBytesReceived(binary, t.AddMilliseconds(20)).IsExhausted);

        var final = detector.OnBytesReceived(binary, t.AddMilliseconds(30));
        Assert.True(final.IsExhausted);
        Assert.Equal(AutoBaudState.Exhausted, detector.State);
        Assert.Equal(57600, final.SwitchToBaudRate);
    }

    [Fact]
    public void AutoBaudDetector_ShortLineEvaluatesAfter150msQuietGap()
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero);
        var detector = new AutoBaudDetector(fallbackBaudRate: 115200);

        // 12 bytes without newline -> waits for quiet gap
        var shortClean = Encoding.ASCII.GetBytes("Boot OK 1234");
        var s1 = detector.OnBytesReceived(shortClean, t0);
        Assert.Null(s1.EnteredVerifyingBaudRate);
        Assert.Equal(AutoBaudState.Probing, detector.State);

        // At 160ms quiet gap -> evaluates and enters Verifying, replaying the 12 bytes
        var tick = detector.OnTick(t0.AddMilliseconds(160));
        Assert.Equal(AutoBaudState.Verifying, detector.State);
        Assert.Equal(115200, tick.EnteredVerifyingBaudRate);
        Assert.Equal("Boot OK 1234", Encoding.ASCII.GetString(tick.ForwardBytes!));
    }
}
