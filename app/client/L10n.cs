// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows.Data;
using System.Windows.Markup;

namespace NekoDrop;

/// <summary>Resources for code and live XAML bindings; "auto" follows the Windows display language.</summary>
public sealed class L : INotifyPropertyChanged
{
    static readonly ResourceManager Strings = new("NekoDrop.Resources.Strings", typeof(L).Assembly);
    public static L Instance { get; } = new();
    public static bool Zh { get; private set; } = Detect("auto");
    public event PropertyChangedEventHandler? PropertyChanged;
    L() { }

    static bool Detect(string choice) => choice switch
    {
        "zh" => true,
        "en" => false,
        _ => CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
    };

    public static void Use(string choice)
    {
        var zh = Detect(choice);
        if (zh == Zh) return;
        Zh = zh;
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs("Item[]"));
    }

    public string this[string key] => T(key);
    public static string T(string key) =>
        Strings.GetString(key, Zh ? CultureInfo.GetCultureInfo("zh-Hans") : CultureInfo.InvariantCulture) ?? key;
    public static string F(string key, params object[] args) => string.Format(T(key), args);
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    public TExtension() : this("") { }
    public string Key { get; set; } = key;
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = L.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
