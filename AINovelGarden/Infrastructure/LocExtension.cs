using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using AINovelGarden.Services;

namespace AINovelGarden.Infrastructure;

/// <summary>
/// XAML MarkupExtension that binds directly to LocalizationService.Instance[Key],
/// allowing live UI language switching across all open windows without restarting.
/// Usage: Text="{infra:Loc Main.Nav.Writing}"
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = string.Empty;

    public LocExtension()
    {
    }

    public LocExtension(string key)
    {
        Key = key;
    }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = LocalizationService.Instance,
            Mode = BindingMode.OneWay
        };

        if (serviceProvider.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget target &&
            target.TargetObject is Setter)
        {
            return binding;
        }

        return binding.ProvideValue(serviceProvider);
    }
}
