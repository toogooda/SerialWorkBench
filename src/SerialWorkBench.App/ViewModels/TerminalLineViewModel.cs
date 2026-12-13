using CommunityToolkit.Mvvm.ComponentModel;
using SerialWorkBench.Core.Models;
using SerialWorkBench.Core.Terminal;

namespace SerialWorkBench.App.ViewModels;

/// <summary>
/// Lightweight UI line item updated in-place as characters arrive on an open port line.
/// </summary>
public sealed partial class TerminalLineViewModel : ObservableObject
{
    public long LineId { get; }
    public string DeviceId { get; }
    public DateTimeOffset StartTimestamp { get; }
    public DateTimeOffset? PreviousTimestamp { get; private set; }
    public bool IsSystemNote { get; }

    [ObservableProperty]
    private string _timestampText;

    [ObservableProperty]
    private string _portLabel;

    [ObservableProperty]
    private string _colorHex;

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private bool _isComplete;

    [ObservableProperty]
    private bool _wasGuardWrapped;

    public string FormattedPortTag => $"[{PortLabel}]";
    public bool IsOpenLive => !IsComplete && !IsSystemNote;

    public TerminalLineViewModel(
        TerminalLineSnapshot snapshot,
        DateTimeOffset? previousTimestamp,
        TimestampDisplayMode timestampMode)
    {
        LineId = snapshot.LineId;
        DeviceId = snapshot.DeviceId;
        StartTimestamp = snapshot.StartTimestamp;
        PreviousTimestamp = previousTimestamp;
        IsSystemNote = snapshot.IsSystemNote;

        _timestampText = TimestampFormatter.Format(snapshot.StartTimestamp, previousTimestamp, timestampMode);
        _portLabel = snapshot.PortLabel;
        _colorHex = snapshot.ColorHex;
        _text = snapshot.Text;
        _isComplete = snapshot.IsComplete;
        _wasGuardWrapped = snapshot.WasGuardWrapped;
    }

    public void RefreshTimestamp(TimestampDisplayMode mode, DateTimeOffset? previousTimestamp = null, bool updatePrevious = false)
    {
        if (updatePrevious)
        {
            PreviousTimestamp = previousTimestamp;
        }

        var formatted = TimestampFormatter.Format(StartTimestamp, PreviousTimestamp, mode);
        if (!string.Equals(TimestampText, formatted, StringComparison.Ordinal))
        {
            TimestampText = formatted;
        }
    }

    public void UpdateFrom(TerminalLineSnapshot snapshot)
    {
        if (!string.Equals(Text, snapshot.Text, StringComparison.Ordinal))
        {
            Text = snapshot.Text;
        }

        if (IsComplete != snapshot.IsComplete)
        {
            IsComplete = snapshot.IsComplete;
            OnPropertyChanged(nameof(IsOpenLive));
        }

        if (WasGuardWrapped != snapshot.WasGuardWrapped)
        {
            WasGuardWrapped = snapshot.WasGuardWrapped;
        }
    }

    public void UpdatePortAppearance(string newLabel, string newColorHex)
    {
        if (!string.Equals(PortLabel, newLabel, StringComparison.Ordinal))
        {
            PortLabel = newLabel;
            OnPropertyChanged(nameof(FormattedPortTag));
        }

        if (!string.Equals(ColorHex, newColorHex, StringComparison.OrdinalIgnoreCase))
        {
            ColorHex = newColorHex;
        }
    }

    public TerminalLineSnapshot ToSnapshot() => new(
        LineId,
        StartTimestamp,
        DeviceId,
        PortLabel,
        ColorHex,
        Text,
        IsComplete,
        WasGuardWrapped,
        IsSystemNote);

    public string ToPlainTextLine() => $"{TimestampText}  {FormattedPortTag} {Text}";
}
