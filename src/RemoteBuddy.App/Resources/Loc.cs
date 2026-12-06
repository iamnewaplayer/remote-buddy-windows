// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Resources;

public sealed class LocalizationProxy : INotifyPropertyChanged
{
    public static LocalizationProxy Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    private LocalizationProxy()
    {
        AppLocalization.LanguageChanged += OnLanguageChanged;
    }

    public string this[string key] => AppLocalization.Get(key);

    private void OnLanguageChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(NotifyAll);
            return;
        }
        NotifyAll();
    }

    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
}

[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key)
    {
        Key = key;
    }

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public string? StringFormat { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = LocalizationProxy.Instance,
            Mode = BindingMode.OneWay
        };
        if (!string.IsNullOrEmpty(StringFormat))
        {
            binding.StringFormat = StringFormat;
        }
        return binding.ProvideValue(serviceProvider);
    }
}
