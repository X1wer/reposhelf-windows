// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using RepoShelf.App.Localization;
using RepoShelf.App.ViewModels;
using RepoShelf.Core.Net;
using MdBlock = Markdig.Syntax.Block;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdInline = Markdig.Syntax.Inlines.Inline;
using WpfInline = System.Windows.Documents.Inline;

namespace RepoShelf.App.Markdown;

/// <summary>
/// Shows a README or release notes natively – no web view, no JavaScript, no HTML. Pictures are loaded only on request
/// (or automatically if the user allowed it), and only from GitHub's own addresses. Links outside GitHub are opened in
/// the browser after a question.
/// </summary>
public sealed class MarkdownView : ContentControl
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(nameof(Markdown), typeof(string), typeof(MarkdownView),
        new PropertyMetadata(null, (d, _) => ((MarkdownView)d).Render()));

    public static readonly DependencyProperty OwnerProperty = DependencyProperty.Register(nameof(Owner), typeof(string), typeof(MarkdownView),
        new PropertyMetadata(null, (d, _) => ((MarkdownView)d).Render()));

    public static readonly DependencyProperty RepositoryProperty = DependencyProperty.Register(nameof(Repository), typeof(string), typeof(MarkdownView),
        new PropertyMetadata(null, (d, _) => ((MarkdownView)d).Render()));

    public static readonly DependencyProperty LoadImagesProperty = DependencyProperty.Register(nameof(LoadImages), typeof(bool), typeof(MarkdownView),
        new PropertyMetadata(false));

    private const int MaxBlocks = 2000;
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseAutoLinks().UseTaskLists().Build();
    private int _blocks;

    public string? Markdown { get => (string?)GetValue(MarkdownProperty); set => SetValue(MarkdownProperty, value); }

    public string? Owner { get => (string?)GetValue(OwnerProperty); set => SetValue(OwnerProperty, value); }

    public string? Repository { get => (string?)GetValue(RepositoryProperty); set => SetValue(RepositoryProperty, value); }

    public bool LoadImages { get => (bool)GetValue(LoadImagesProperty); set => SetValue(LoadImagesProperty, value); }

    private void Render()
    {
        if (string.IsNullOrEmpty(Markdown))
        {
            Content = null;
            return;
        }
        var doc = Markdig.Markdown.Parse(Markdown, Pipeline);
        var panel = new StackPanel();
        _blocks = 0;
        foreach (var block in doc)
        {
            AddBlock(panel.Children, block, 0);
        }
        Content = panel;
    }

    private void AddBlock(UIElementCollection target, MdBlock block, int depth)
    {
        if (++_blocks > MaxBlocks || depth > 8)
        {
            return;
        }
        switch (block)
        {
            case HeadingBlock h:
                var heading = Text(h.Inline);
                heading.FontSize = h.Level switch { 1 => 24, 2 => 21, 3 => 19, _ => 17 };
                heading.SetResourceReference(TextBlock.FontWeightProperty, "RsHeadingWeight");
                heading.Margin = new Thickness(0, 14, 0, 6);
                target.Add(heading);
                break;
            case ParagraphBlock p:
                var para = Text(p.Inline);
                para.Margin = new Thickness(0, 0, 0, 10);
                target.Add(para);
                break;
            case ListBlock list:
                var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var row = new DockPanel { Margin = new Thickness(depth * 12, 0, 0, 4) };
                    var bullet = new TextBlock { Text = list.IsOrdered ? $"{number++}." : "•", Width = 28, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 8, 0) };
                    DockPanel.SetDock(bullet, Dock.Left);
                    row.Children.Add(bullet);
                    var inner = new StackPanel();
                    foreach (var child in item)
                    {
                        AddBlock(inner.Children, child, depth + 1);
                    }
                    row.Children.Add(inner);
                    target.Add(row);
                }
                break;
            case QuoteBlock q:
                var quote = new StackPanel();
                foreach (var child in q)
                {
                    AddBlock(quote.Children, child, depth + 1);
                }
                var border = new Border { BorderThickness = new Thickness(4, 0, 0, 0), Padding = new Thickness(12, 4, 0, 4), Margin = new Thickness(0, 0, 0, 10), Child = quote };
                border.SetResourceReference(Border.BorderBrushProperty, "RsBorderBrush");
                target.Add(border);
                break;
            case FencedCodeBlock or CodeBlock:
                var code = new TextBlock
                {
                    Text = string.Join("\n", ((LeafBlock)block).Lines.Lines.Take(((LeafBlock)block).Lines.Count).Select(l => l.ToString())),
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                    TextWrapping = TextWrapping.Wrap,
                };
                var codeBox = new Border { Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), CornerRadius = new CornerRadius(6), Child = code };
                codeBox.SetResourceReference(Border.BackgroundProperty, "RsNavBrush");
                target.Add(codeBox);
                break;
            case ThematicBreakBlock:
                var line = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 12) };
                line.SetResourceReference(Border.BackgroundProperty, "RsBorderBrush");
                target.Add(line);
                break;
            case MdTable table:
                target.Add(TableGrid(table));
                break;
            case HtmlBlock:
                break; // HTML is never interpreted
            case ContainerBlock container:
                foreach (var child in container)
                {
                    AddBlock(target, child, depth + 1);
                }
                break;
        }
    }

    private UIElement TableGrid(MdTable table)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        var columns = table.OfType<MdTableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
        for (var c = 0; c < Math.Min(columns, 12); c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        var r = 0;
        foreach (var row in table.OfType<MdTableRow>().Take(200))
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var c = 0;
            foreach (var cell in row.OfType<MdTableCell>().Take(12))
            {
                var panel = new StackPanel { Margin = new Thickness(0, 2, 16, 2) };
                foreach (var child in cell)
                {
                    AddBlock(panel.Children, child, 1);
                }
                if (row.IsHeader)
                {
                    TextElement.SetFontWeight(panel, FontWeights.Bold);
                }
                Grid.SetRow(panel, r);
                Grid.SetColumn(panel, c++);
                grid.Children.Add(panel);
            }
            r++;
        }
        return new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid };
    }

    private TextBlock Text(ContainerInline? inlines)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap };
        if (inlines is not null)
        {
            foreach (var i in inlines)
            {
                if (Convert(i) is WpfInline w)
                {
                    tb.Inlines.Add(w);
                }
            }
        }
        return tb;
    }

    private WpfInline? Convert(MdInline inline)
    {
        switch (inline)
        {
            case LiteralInline lit:
                return new Run(Core.Util.TextSafety.Sanitize(lit.Content.ToString()));
            case CodeInline code:
                var run = new Run(code.Content) { FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New") };
                run.SetResourceReference(TextElement.BackgroundProperty, "RsNavBrush");
                return run;
            case LineBreakInline br:
                return br.IsHard ? new LineBreak() : new Run(" ");
            case HtmlEntityInline entity:
                return new Run(entity.Transcoded.ToString());
            case HtmlInline:
                return null;
            case EmphasisInline em:
                Span span = em.DelimiterCount >= 2 ? new Bold() : new Italic();
                if (em.DelimiterChar == '~')
                {
                    span = new Span();
                    span.TextDecorations = TextDecorations.Strikethrough;
                }
                AddChildren(span, em);
                return span;
            case AutolinkInline auto:
                return Link(auto.Url, new Run(auto.Url));
            case LinkInline { IsImage: true } image:
                return ImagePlaceholder(image);
            case LinkInline link:
                var label = new Span();
                AddChildren(label, link);
                return Link(link.Url, label);
            case ContainerInline container:
                var c = new Span();
                AddChildren(c, container);
                return c;
            default:
                return null;
        }
    }

    private void AddChildren(Span span, ContainerInline container)
    {
        foreach (var child in container)
        {
            if (Convert(child) is WpfInline w)
            {
                span.Inlines.Add(w);
            }
        }
    }

    /// <summary>A link: GitHub addresses open at once, others after a question. Only https.</summary>
    private WpfInline Link(string? url, WpfInline content)
    {
        var target = Resolve(url, image: false);
        if (target is null)
        {
            return content;
        }
        var link = new Hyperlink(content) { ToolTip = target.AbsoluteUri };
        link.SetResourceReference(TextElement.ForegroundProperty, "RsAccentBrush");
        link.Click += async (_, _) =>
        {
            if (Application.Current.MainWindow?.DataContext is not MainViewModel main)
            {
                return;
            }
            var github = target.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || target.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase);
            if (github || await main.AskAsync(Loc.Get("Details_LinkConfirm_Title"), Loc.F("Details_LinkConfirm_Text", target.Host), Loc.Get("Details_LinkConfirm_Yes"), Loc.Get("Common_Cancel")))
            {
                Core.Platform.RunningApps.OpenUrl(target);
            }
        };
        return link;
    }

    private WpfInline ImagePlaceholder(LinkInline image)
    {
        var alt = string.Concat(image.Descendants<LiteralInline>().Select(l => l.Content.ToString()));
        var source = Resolve(image.Url, image: true);
        var container = new InlineUIContainer();
        if (source is null || !SecureHttp.IsAllowed(source) || source.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return new Run(string.IsNullOrWhiteSpace(alt) ? string.Empty : $"[{alt}]");
        }
        var button = new Button
        {
            Content = string.IsNullOrWhiteSpace(alt) ? Loc.Get("Details_ShowImage") : $"{Loc.Get("Details_ShowImage")}: {alt}",
            Margin = new Thickness(0, 4, 0, 4),
            Padding = new Thickness(10, 4, 10, 4),
        };
        async void Load()
        {
            button.IsEnabled = false;
            if (Application.Current.MainWindow?.DataContext is MainViewModel main)
            {
                try
                {
                    var bytes = await main.Services.Http.GetBytesAsync(source, 5 * 1024 * 1024, null, CancellationToken.None);
                    if (AppTileViewModel.ImageFromBytes(bytes, 800) is ImageSource img)
                    {
                        container.Child = new Image { Source = img, MaxWidth = Math.Min(800, img.Width), Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 4) };
                        return;
                    }
                }
                catch (Exception e) when (e is HttpFailureException or HttpRequestException or TaskCanceledException)
                {
                }
            }
            button.Content = string.IsNullOrWhiteSpace(alt) ? "×" : $"[{alt}]";
        }
        button.Click += (_, _) => Load();
        container.Child = button;
        if (LoadImages)
        {
            Load();
        }
        return container;
    }

    /// <summary>Absolute https address; relative paths are resolved inside the repository.</summary>
    private Uri? Resolve(string? url, bool image)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith('#'))
        {
            return null;
        }
        if (Uri.TryCreate(url, UriKind.Absolute, out var abs))
        {
            return abs.Scheme == Uri.UriSchemeHttps ? abs : null;
        }
        if (Owner is null || Repository is null || url.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }
        var path = url.TrimStart('.', '/');
        return image
            ? new Uri($"https://raw.githubusercontent.com/{Owner}/{Repository}/HEAD/{path}")
            : new Uri($"https://github.com/{Owner}/{Repository}/blob/HEAD/{path}");
    }
}
