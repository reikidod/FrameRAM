using System.Collections.ObjectModel;
using System.Diagnostics;
using RamTune.Models;

namespace RamTune.ViewModels;

public sealed class ExtremeModeViewModel : ObservableObject
{
    private readonly List<(ProcessInfo Proc, bool WasTrimmed)> _blockedProcesses;
    private readonly MemorySnapshot _beforeSnapshot;
    private readonly MemorySnapshot _afterSnapshot;

    public ObservableCollection<(string Name, string Status, string FreedBytes)> BlockedProcesses { get; }
    public ObservableCollection<(string Key, string Value)> Summary { get; }

    public ExtremeModeViewModel(List<(ProcessInfo Proc, bool WasTrimmed)> blockedProcesses, MemorySnapshot beforeSnapshot, MemorySnapshot afterSnapshot)
    {
        _blockedProcesses = blockedProcesses;
        _beforeSnapshot = beforeSnapshot;
        _afterSnapshot = afterSnapshot;

        BlockedProcesses = new ObservableCollection<(string Name, string Status, string FreedBytes)>();
        Summary = new ObservableCollection<(string Key, string Value)>();

        // Build blocked processes collection
        foreach (var (proc, wasTrimmed) in _blockedProcesses)
        {
            string status = wasTrimmed ? "Остановлен" : "Не удалось";
            string freedBytes = wasTrimmed ? $"~{Math.Max(1, (proc.WorkingSetBytes / 1024 / 1024))} МБ" : "0 МБ";
            BlockedProcesses.Add((proc.Name, status, freedBytes));
        }

        // Build summary
        int trimmedCount = _blockedProcesses.Count(p => p.WasTrimmed);
        long totalFreed = _blockedProcesses
            .Where(p => p.WasTrimmed)
            .Sum(p => p.Proc.WorkingSetBytes);

        Summary.Add(($"Процессов остановлено", $"{trimmedCount}"));
        Summary.Add(($"Свободно памяти", $"{Math.Max(1, totalFreed / 1024 / 1024)} МБ"));
        Summary.Add(($"Доступно до", $"{(_afterSnapshot.AvailableGb):0.0} ГБ"));
        Summary.Add(($"Занято до", $"{(_beforeSnapshot.UsedGb):0.0} ГБ"));
    }
}