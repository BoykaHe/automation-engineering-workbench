using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TiaMcp.Logic.ModelContextProtocol;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>One network that writes the traced tag; opening it shows the block at that network.</summary>
public sealed class SampleWriterRow(SignalWriter writer)
{
    public SignalWriter Writer { get; } = writer;
    public string Label => Loc.Current.T("Sample.TraceWriter", Writer.Block, Writer.Network, Writer.Element ?? Writer.AccessKind);
    public string Title => Writer.NetworkTitle;
}

public sealed partial class EngineeringViewModel
{
    /// <summary>The read-only sample project is open in place of a TIA project.</summary>
    public bool IsSample => _sample != null;
    public string SampleName => _sample?.ProjectName ?? "";
    public IReadOnlyList<string> TraceSymbols => _sample?.TraceTargets.Select(target => target.Symbol).ToArray() ?? [];
    private string? _traceSymbol;
    private IReadOnlyList<SampleWriterRow> _traceWriters = [];
    public IReadOnlyList<SampleWriterRow> TraceWriters { get => _traceWriters; private set => Set(ref _traceWriters, value); }
    public bool TraceEmpty => _traceSymbol != null && TraceWriters.Count == 0;

    /// <summary>Picking a tag lists the networks that write it, from the sample's exports alone.</summary>
    public string? TraceSymbol
    {
        get => _traceSymbol;
        set
        {
            if (!Set(ref _traceSymbol, value)) return;
            TraceWriters = _sample == null || string.IsNullOrWhiteSpace(value) ? []
                // Accesses of unknown direction follow the proven writers; their label names the direction.
                : _sample.Trace(value) is var trace ? trace.Writers.Concat(trace.PossibleWriters).Select(writer => new SampleWriterRow(writer)).ToArray() : [];
            Raise(nameof(TraceEmpty));
        }
    }

    /// <summary>Raised with the one-based network number once a traced writer's block is read.</summary>
    internal event Action<int>? NetworkRequested;

    internal async Task OpenSampleAsync(SampleProjectClient sample)
    {
        CloseSample();
        ClearPresentation();
        _sample = sample;
        RaiseSample();
        _activity.AppendLocalized("Sample.Opened", sample.ProjectName);
        await LoadDevicesAsync(sample.ProjectName);
    }

    internal void CloseSample()
    {
        if (_sample == null) return;
        ClearPresentation();
        _sample.Dispose();
        _sample = null;
        _traceSymbol = null;
        TraceWriters = [];
        RaiseSample();
        _activity.AppendLocalized("Sample.Closed");
    }

    private void RaiseSample()
    {
        Raise(nameof(IsSample)); Raise(nameof(SampleName)); Raise(nameof(TraceSymbols)); Raise(nameof(TraceSymbol)); Raise(nameof(TraceEmpty));
        Raise(nameof(CanExportXml));
        foreach (var command in new[] { Export, Import, Compile, Inspect, Save, SaveToLibrary }) command.RaiseCanExecuteChanged();
    }

    public async Task OpenWriterAsync(SampleWriterRow row)
    {
        if (Blocks.FirstOrDefault(block => block.Name == row.Writer.Block) is not { } block) return;
        Document = ProjectDocument.Render;
        FocusedBlock = block;
        await ReadFocusedBlockAsync();
        if (FocusedBlock == block) NetworkRequested?.Invoke(row.Writer.Network);
    }
}
