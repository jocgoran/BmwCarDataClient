using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BmwCarDataClient.Localization;
using ModernWpf.Controls;

namespace BmwCarDataClient
{
    /// <summary>
    /// Small help box placed above a response box. It looks for BMW CarData error
    /// codes (e.g. CU-429, CU-124) in <see cref="Source"/> and explains them in plain
    /// language; it stays hidden when the text contains no known code.
    /// Usage: &lt;local:ErrorHint Source="{Binding ContainersJson}" /&gt;
    /// </summary>
    public class ErrorHint : Border
    {
        public static readonly DependencyProperty SourceProperty =
            DependencyProperty.Register(nameof(Source), typeof(string), typeof(ErrorHint),
                new PropertyMetadata(null, (d, _) => ((ErrorHint)d).Update()));

        /// <summary>The response/status text to inspect.</summary>
        public string? Source
        {
            get => (string?)GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x40, 0x00)), VerticalAlignment = VerticalAlignment.Center };

        // Code(s) -> resource key, in display order
        private static readonly (string[] Codes, string Key)[] Hints =
        {
            (new[] { "CU-429" }, "Hint_RateLimit"),
            (new[] { "CU-124" }, "Hint_MaxContainers"),
            (new[] { "CU-104" }, "Hint_NoVinPermission"),
            (new[] { "CU-105" }, "Hint_UnknownContainer"),
            (new[] { "CU-100", "CU-101", "CU-102", "CU-103" }, "Hint_LoginAgain"),
            (new[] { "CU-500", "CU-503" }, "Hint_ServerProblem"),
        };

        private static readonly Regex CodePattern = new(@"CU-\d{3}", RegexOptions.Compiled);

        public ErrorHint()
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xCE));
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD2, 0x92, 0x00));
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(4);
            Padding = new Thickness(10, 8, 10, 8);
            Margin = new Thickness(0, 4, 0, 6);
            Visibility = Visibility.Collapsed;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = new SymbolIcon(Symbol.Help) { Foreground = BorderBrush, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_text, 1);
            grid.Children.Add(icon);
            grid.Children.Add(_text);
            Child = grid;

            // Re-translate when the user switches language (only while on screen, so pages can be released)
            Loaded += (_, _) => { TranslationSource.Instance.PropertyChanged += OnLanguageChanged; Update(); };
            Unloaded += (_, _) => TranslationSource.Instance.PropertyChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Dispatcher.Invoke(Update);

        /// <summary>Plain-language explanations for the codes found in the text (empty if none).</summary>
        public static List<string> Explain(string? text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            var found = new HashSet<string>(CodePattern.Matches(text).Select(m => m.Value));
            foreach (var (codes, key) in Hints)
                if (codes.Any(found.Contains)) result.Add(TranslationSource.Instance[key]);
            return result;
        }

        private void Update()
        {
            var lines = Explain(Source);
            _text.Text = string.Join("\n\n", lines);
            Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
