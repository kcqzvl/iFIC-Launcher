using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private (Control View, Func<MemoryAllocationSettings> Read) MemorySettings(MemoryAllocationSettings? allocation)
    {
        var saved = allocation ?? new();
        var memory = GameMemory.Read();
        var initialMiB = Math.Clamp(saved.CustomMiB, GameMemory.MinimumMiB, memory.MaximumAllocationMiB);
        var automatic = new RadioButton { GroupName = "GameMemory", Content = T("自动分配", "Automatic"), IsChecked = saved.Automatic };
        var custom = new RadioButton { GroupName = "GameMemory", Content = T("自定义", "Custom"), IsChecked = !saved.Automatic };
        var amount = new InlineNumber(InlineSaveHint)
        {
            Minimum = GameMemory.MinimumMiB, Maximum = memory.MaximumAllocationMiB, Increment = 256,
            Value = initialMiB,
            ShowButtonSpinner = false, AllowSpin = false, ClipValueToMinMax = true, FormatString = "0", Width = 99,
            NumberFormat = model.Language.Culture.NumberFormat
        };
        var slider = new Slider
        {
            Minimum = GameMemory.MinimumMiB, Maximum = memory.MaximumAllocationMiB,
            SmallChange = 256, LargeChange = 1024,
            Value = initialMiB, VerticalAlignment = VerticalAlignment.Center
        };
        var amountName = T("自定义内存 (MiB)", "Custom memory (MiB)");
        Avalonia.Automation.AutomationProperties.SetName(amount, amountName);
        Avalonia.Automation.AutomationProperties.SetName(slider, amountName);
        var collect = new CheckBox
        {
            Content = T("启动前回收启动器内存", "Reclaim launcher memory before starting"),
            IsChecked = saved.CollectBeforeLaunch
        };
        var values = Bar(slider, Inline(5, amount, Label("MiB", 12)));
        values.MinWidth = 240;
        var customRow = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 18 };
        Place(customRow, custom, 0, 0);
        Place(customRow, values, 0, 1);
        var used = Label("", 13);
        var allocated = Label("", 13);
        var meter = new Grid
        {
            Height = 5, Background = palette.Frame,
            ColumnDefinitions = new("*,*,*")
        };
        Place(meter, new Border { Background = palette.Action }, 0, 0);
        Place(meter, new Border { Background = Blue }, 0, 1);
        var summary = Bar(Stack(3, Label(T("已使用内存", "System memory used"), 12), used),
            Stack(3, Label(T("游戏分配", "Game allocation"), 12), allocated));
        var content = Stack(7, Label(T("内存分配", "Memory allocation"), 16), automatic, customRow, collect, meter, summary);
        var panel = Panel(content);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => { memory = GameMemory.Read(); UpdateSummary(); };
        panel.AttachedToVisualTree += (_, _) => { memory = GameMemory.Read(); UpdateSummary(); timer.Start(); };
        panel.DetachedFromVisualTree += (_, _) => timer.Stop();
        custom.IsCheckedChanged += (_, _) => UpdateSummary();
        slider.ValueChanged += (_, _) => amount.Value = (int)Math.Round(slider.Value);
        amount.ValueChanged += (_, _) =>
        {
            if (amount.Value.HasValue) slider.Value = (double)amount.Value.Value;
            UpdateSummary();
        };
        amount.SavedValue = () => Math.Clamp((Settings.MemoryAllocation ?? new()).CustomMiB,
            GameMemory.MinimumMiB, memory.MaximumAllocationMiB);
        amount.Save = () => SaveField(() =>
        {
            var saved = Settings.MemoryAllocation ?? new();
            var value = Read().CustomMiB;
            if (value != saved.CustomMiB)
                model.SaveSettings(Settings with { MemoryAllocation = saved with { CustomMiB = value } });
        });
        UpdateSummary();
        return (panel, Read);

        MemoryAllocationSettings Read() => new(custom.IsChecked != true,
            (int)(amount.Value ?? GameMemory.DefaultMiB), collect.IsChecked == true);

        void UpdateSummary()
        {
            values.IsEnabled = custom.IsChecked == true;
            var total = memory.TotalMiB;
            var budget = GameMemory.Resolve(Read(), memory);
            var available = memory.AvailableMiB;
            var usedMiB = available is { } free ? Math.Clamp(total - free, 0, total) : 0;
            used.Text = available.HasValue ? GiB(usedMiB) + " / " + GiB(total) : T("总计 ", "Total ") + GiB(total);
            allocated.Text = GiB(budget) + (available is { } freeMiB
                ? T($"（可用 {GiB(freeMiB)}）", $" ({GiB(freeMiB)} available)") : "");
            var shownAllocation = Math.Min(budget, total - usedMiB);
            meter.ColumnDefinitions[0].Width = new GridLength(usedMiB, GridUnitType.Star);
            meter.ColumnDefinitions[1].Width = new GridLength(shownAllocation, GridUnitType.Star);
            meter.ColumnDefinitions[2].Width = new GridLength(total - usedMiB - shownAllocation, GridUnitType.Star);
        }

        string GiB(int mib) => (mib / 1024d).ToString("0.0", model.Language.Culture) + " GiB";
    }
}
