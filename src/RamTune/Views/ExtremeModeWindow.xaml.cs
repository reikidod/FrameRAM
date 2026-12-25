using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using RamTune.Services;
using RamTune.UI;

namespace RamTune.Views;

public sealed class ExtremeProcessOption : INotifyPropertyChanged
{
    private bool _isKept;

    public string FileName { get; }
    public string WindowTitle { get; }

    public bool IsKept
    {
        get => _isKept;
        set
        {
            if (_isKept == value) return;
            _isKept = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsKept)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ExtremeProcessOption(string fileName, string windowTitle, bool isKept)
    {
        FileName = fileName;
        WindowTitle = windowTitle;
        _isKept = isKept;
    }
}

public partial class ExtremeModeWindow : Window, INotifyPropertyChanged
{
    private string _additionalKeepProcessesText = string.Empty;

    public ObservableCollection<ExtremeProcessOption> ProcessOptions { get; } = new();

    public string AdditionalKeepProcessesText
    {
        get => _additionalKeepProcessesText;
        set
        {
            if (_additionalKeepProcessesText == value) return;
            _additionalKeepProcessesText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AdditionalKeepProcessesText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KeptCountText)));
        }
    }

    public bool CloseExplorerWindows { get; set; }
    public string KeptCountText
    {
        get
        {
            int manual = AdditionalKeepProcessesText.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            return $"Оставить: {ProcessOptions.Count(x => x.IsKept) + manual}";
        }
    }

    public IReadOnlyList<string> KeepProcessNames
    {
        get
        {
            var names = ProcessOptions.Where(x => x.IsKept).Select(x => x.FileName)
                .Concat(AdditionalKeepProcessesText.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return names;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ExtremeModeWindow(
        IEnumerable<ExtremeModeProcessCandidate> candidates,
        IEnumerable<string> keepProcessNames,
        bool closeExplorerWindows)
    {
        InitializeComponent();
        Opacity = 0;
        Loaded += (_, _) => Motion.RevealWindow(this, DialogSurface,
            durationMilliseconds: 240, offsetY: 10, startScale: 0.986);

        var keep = new HashSet<string>(
            keepProcessNames.Select(Normalize).Where(x => x.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates.OrderBy(x => x.FileName, StringComparer.CurrentCultureIgnoreCase))
        {
            var name = Normalize(candidate.FileName);
            ProcessOptions.Add(new ExtremeProcessOption(candidate.FileName, candidate.WindowTitle, keep.Contains(name)));
        }

        var visibleNames = new HashSet<string>(ProcessOptions.Select(x => Normalize(x.FileName)), StringComparer.OrdinalIgnoreCase);
        AdditionalKeepProcessesText = string.Join(", ",
            keep.Where(x => !visibleNames.Contains(x)).Select(x => x + ".exe"));

        CloseExplorerWindows = closeExplorerWindows;
        DataContext = this;

        foreach (var option in ProcessOptions)
            option.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ExtremeProcessOption.IsKept))
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KeptCountText)));
            };
    }

    private static string Normalize(string value)
    {
        var name = value.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Activate_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
