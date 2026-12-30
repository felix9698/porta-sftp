global using static Porta.Locale;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;

namespace Porta;

public sealed class Locale : INotifyPropertyChanged
{
    public static IReadOnlyDictionary<string,string> Choices { get; } = new Dictionary<string,string>
    {
        ["en"]="English", ["ko"]="한국어", ["ja"]="日本語", ["zh-Hans"]="简体中文",
        ["zh-Hant"]="繁體中文", ["de"]="Deutsch", ["es"]="Español",
        ["fr"]="Français", ["pt-BR"]="Português (Brasil)"
    };
    static readonly Dictionary<string,string> fallback=Read("en");
    public static Locale Current { get; } = new();
    volatile Dictionary<string,string> strings=fallback;
    public string Code { get; private set; }="en";
    public string this[string key] => strings.GetValueOrDefault(key) ?? fallback[key];
    public event PropertyChangedEventHandler? PropertyChanged;
    static Dictionary<string,string> Read(string code)
    {
        using var file=typeof(Locale).Assembly.GetManifestResourceStream($"Porta.Locales.{code}.json")
            ?? throw new InvalidDataException($"Missing locale {code}");
        return JsonSerializer.Deserialize<Dictionary<string,string>>(file)!;
    }
    public static string Detect(CultureInfo culture) => culture.TwoLetterISOLanguageName switch
    {
        "zh" => culture.Name is "zh-TW" or "zh-HK" or "zh-MO" or "zh-Hant" ? "zh-Hant" : "zh-Hans",
        "pt" => "pt-BR",
        var code when Choices.ContainsKey(code) => code,
        _ => "en"
    };
    public static string T(string key, params object[] values)
        => values.Length==0 ? Current[key] : string.Format(CultureInfo.CurrentCulture, Current[key], values);
    public void Apply(string? preference)
    {
        string code=preference!=null && Choices.ContainsKey(preference) ? preference : Detect(CultureInfo.CurrentUICulture);
        if(code==Code) return;
        strings=code=="en" ? fallback : Read(code);
        Code=code;
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs("Item[]"));
    }
}

public partial class MainWindow
{
    void SetLanguage(string? choice, bool save)
    {
        Locale.Current.Apply(choice);
        string code=Locale.Current.Code;
        Language=XmlLanguage.GetLanguage(code);
        LanguageLabel.Text=Locale.Choices[code];
        var menu=new ContextMenu { PlacementTarget=LanguageButton, Placement=PlacementMode.Bottom, MinWidth=182 };
        bool followWindows=choice==null || !Locale.Choices.ContainsKey(choice);
        var automatic=new MenuItem { Header=T("UseWindows"), Tag="system", IsChecked=followWindows, Padding=new Thickness(10,6,14,6) };
        automatic.Click+=(_,_)=>SetLanguage(null,true);
        menu.Items.Add(automatic);
        menu.Items.Add(new Separator());
        foreach(var lang in Locale.Choices)
        {
            var item=new MenuItem { Header=lang.Value, Tag=lang.Key, IsChecked=!followWindows && lang.Key==code, Padding=new Thickness(10,6,14,6) };
            item.Click+=(_,_)=>SetLanguage(lang.Key,true);
            menu.Items.Add(item);
        }
        LanguageButton.ContextMenu=menu;
        Heading.Text=T(editing==null ? "New" : "Saved");
        ConnectLabel.Text=T(connecting==null ? "Connect" : "Connecting");
        if(save)
        {
            Save(x=>x.Language=followWindows ? null : code);
            if(writable) LoginMessage("");
            if(client!=null)
            {
                Error("");
                StateText.Text=T(StateText.Foreground==Brushes.IndianRed ? "ConnectionError" : "Connected");
                var selected=Selected();
                Search(this,new RoutedEventArgs());
                foreach(var entry in selected) Listing.SelectedItems.Add(entry);
                if(root?.Header is StackPanel label && label.Children[1] is TextBlock name) name.Text=T("Root");
                if(busy==null) IdleStatus();
            }
        }
    }

    void OpenLanguages(object sender,RoutedEventArgs e) => LanguageButton.ContextMenu.IsOpen=true;
}
