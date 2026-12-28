using System.Collections.Concurrent;
using System.ComponentModel;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Hydronom.Studio.Client.Localization;

namespace Hydronom.Studio.Controls;

/// <summary><c>{c:Tr key}</c>: text from the language resources that follows a language change.</summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    private static readonly ConcurrentDictionary<string, Entry> Entries = new(StringComparer.Ordinal);

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(Entry.Value)) { Source = Entries.GetOrAdd(key, k => new Entry(k)), Mode = BindingMode.OneWay };

    public sealed class Entry : INotifyPropertyChanged
    {
        private readonly string _key;

        public Entry(string key)
        {
            _key = key;
            Localizer.Instance.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Localizer.Language)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            };
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public string Value => Localizer.Instance[_key];
    }
}
