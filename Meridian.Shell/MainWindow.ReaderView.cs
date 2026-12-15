using Meridian.Core.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Markup;
using Windows.System;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private Border? _readerOverlay;
    private BrowserTab? _readerTab;
    private Visibility _readerPreviousVisibility;
    private int _readerRequest;
    internal string ReaderTextForTest { get; private set; } = "";
    internal bool ReaderVisibleForTest => _readerOverlay is not null;

    private void InitializeReaderView()
    {
        AddAccel(VirtualKey.R, VirtualKeyModifiers.Menu, () => _ = ToggleReaderViewAsync());
        if (SidebarStartPageButton.Parent is not StackPanel library) return;
        var icon = new FontIcon { Glyph = "\uE736", FontSize = 15 };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        content.Children.Add(icon);
        content.Children.Add(new TextBlock { Text = "Reader View", FontSize = 13 });
        var action = (Button)XamlReader.Load("""
            <Button xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Height="30" Padding="8,0" HorizontalAlignment="Stretch" HorizontalContentAlignment="Left"
                    Background="Transparent" BorderThickness="0" CornerRadius="8" />
            """);
        action.Content = content;
        AutomationProperties.SetName(action, "Toggle Reader View (Alt+R)");
        ToolTipService.SetToolTip(action, "Toggle Reader View (Alt+R)");
        action.Click += async (_, _) => await ToggleReaderViewAsync();
        library.Children.Insert(library.Children.IndexOf(SidebarStartPageButton) + 1, action);
    }

    internal async Task<bool> ToggleReaderViewAsync(bool showUnavailable = true)
    {
        if (CloseReaderView(focusSource: true)) return true;
        var serial = ++_readerRequest;
        var tab = ActiveTab;
        var address = tab?.Engine.State.Uri;
        if (tab is null || address is null || address.Scheme is not ("https" or "http"))
        {
            if (showUnavailable) await ShowReaderUnavailableAsync();
            return false;
        }

        try
        {
            var json = await tab.Engine.ExecuteScriptAsync(VisibleReaderScript);
            if (serial != _readerRequest || !ReferenceEquals(ActiveTab, tab) || tab.Engine.State.Uri != address)
                return false;
            var result = ReaderExtraction.ParseResult(json);
            if (result is null || string.IsNullOrWhiteSpace(result.Text) ||
                !Uri.TryCreate(result.Url, UriKind.Absolute, out var extracted) || extracted != address)
            {
                if (showUnavailable) await ShowReaderUnavailableAsync();
                return false;
            }

            if (IsSidebarVisible) SetSidebarOpenWithMotion(false, animate: false);
            ShowReaderOverlay(tab, result, address);
            return true;
        }
        catch (Exception ex)
        {
            Diagnostics.Log("WARN", $"Reader view unavailable: {ex.GetType().Name}");
            if (showUnavailable && serial == _readerRequest) await ShowReaderUnavailableAsync();
            return false;
        }
    }

    private async Task ShowReaderUnavailableAsync()
    {
        if (RootGrid.XamlRoot is not { } xamlRoot) return;
        try
        {
            await new ContentDialog
            {
                XamlRoot = xamlRoot, Title = "Reader View isn’t available",
                Content = "There isn’t a readable article on this page, or the site is restricting access.",
                CloseButtonText = "OK"
            }.ShowAsync();
        }
        catch (InvalidOperationException) { }
    }

    private void ShowReaderOverlay(BrowserTab tab, ReaderResult article, Uri address)
    {
        var panel = (Border)XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Background="{ThemeResource ApplicationPageBackgroundThemeBrush}">
                <ScrollViewer HorizontalScrollMode="Disabled" HorizontalScrollBarVisibility="Disabled"
                              VerticalScrollBarVisibility="Auto" IsTabStop="True"
                              AutomationProperties.Name="Reader article" />
            </Border>
            """);
        var scroll = (ScrollViewer)panel.Child;
        var details = new StackPanel
        {
            MaxWidth = 760, Spacing = 16, Padding = new Thickness(30, 22, 30, 46),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var close = new Button { Content = "Back to webpage", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => CloseReaderView(focusSource: true);
        details.Children.Add(close);
        var site = new TextBlock { Text = address.IdnHost, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        details.Children.Add(site);
        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(article.Title) ? "Reader View" : article.Title,
            FontSize = 34, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        details.Children.Add(title);
        var body = new RichTextBlock { FontSize = 18, LineHeight = 28, IsTextSelectionEnabled = true };
        foreach (var chunk in article.Text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 14) };
            paragraph.Inlines.Add(new Run { Text = chunk });
            body.Blocks.Add(paragraph);
        }
        details.Children.Add(body);
        scroll.Content = details;

        _readerOverlay = panel;
        _readerTab = tab;
        ReaderTextForTest = article.Text;
        WebViewHost.Children.Add(panel);
        if (tab.Engine.Surface is UIElement surface)
        {
            _readerPreviousVisibility = surface.Visibility;
            surface.Visibility = Visibility.Collapsed;
        }
        close.Focus(FocusState.Programmatic);
    }

    internal bool CloseReaderView(bool focusSource = false)
    {
        _readerRequest++;
        if (_readerOverlay is not { } panel) return false;
        WebViewHost.Children.Remove(panel);
        _readerOverlay = null;
        if (_readerTab?.Engine.Surface is UIElement surface && ReferenceEquals(ActiveTab, _readerTab))
        {
            surface.Visibility = _readerPreviousVisibility;
            if (focusSource && surface is Control control) control.Focus(FocusState.Programmatic);
        }
        _readerTab = null;
        ReaderTextForTest = "";
        return true;
    }

    // Read only text the live document renders; no parsing fetched source, markup, or hidden sections.
    private const string VisibleReaderScript = """
        (() => {
          const article = document.querySelector("article, main, [role='main']");
          const gate = "dialog[open],[aria-modal=true],[data-paywall],[data-locked=true],[class*='paywall' i],[id*='paywall' i]";
          const excluded = "nav,header,footer,aside,form,button,svg,script,style,template,noscript,[hidden],[inert],[aria-hidden=true]";
          const visible = (el, rect) => {
            if (!rect || rect.width < 1 || rect.height < 1 || el.closest(excluded)) return false;
            for (let n = el; n && n !== document.documentElement; n = n.parentElement) {
              const css = getComputedStyle(n);
              if (css.display === "none" || css.visibility !== "visible" || Number(css.opacity) < 0.08 ||
                  css.contentVisibility === "hidden" || css.filter.includes("blur(")) return false;
              if (n !== document.body && /hidden|clip/.test(css.overflowX + css.overflowY)) {
                const clip = n.getBoundingClientRect();
                if (rect.left >= clip.right || rect.right <= clip.left ||
                    rect.top >= clip.bottom || rect.bottom <= clip.top) return false;
              }
            }
            return true;
          };
          if (!article || !visible(article, article.getBoundingClientRect()) ||
              [...document.querySelectorAll(gate)].some(el => visible(el, el.getBoundingClientRect())))
            return null;
          for (const data of document.querySelectorAll("script[type='application/ld+json']")) {
            try {
              const hasRestricted = node => node && typeof node === "object" &&
                (node.isAccessibleForFree === false || node.isAccessibleForFree === "false" ||
                 Object.values(node).some(hasRestricted));
              if (hasRestricted(JSON.parse(data.textContent))) return null;
            } catch (_) { }
          }
          const range = document.createRange();
          const blocks = [];
          let count = 0;
          for (const block of article.querySelectorAll("h1,h2,h3,h4,p,blockquote,pre,li")) {
            if (block.querySelector("p,li,blockquote,pre") || block.closest(excluded)) continue;
            const walker = document.createTreeWalker(block, NodeFilter.SHOW_TEXT);
            const pieces = [];
            for (let node; (node = walker.nextNode()) && count < 60000;) {
              const text = node.textContent;
              if (!text || !text.trim()) { if (pieces.length) pieces.push(" "); continue; }
              range.selectNodeContents(node);
              const rect = range.getBoundingClientRect();
              if (visible(node.parentElement, rect)) {
                const safe = text.slice(0, 60000 - count);
                count += safe.length;
                pieces.push(safe);
              }
            }
            const text = pieces.join("").replace(/\s+/g, " ").trim();
            if (text) blocks.push(text);
            if (count >= 60000) break;
          }
          const text = blocks.join("\n\n");
          if (text.length < 160) return null;
          return { title: document.title.slice(0, 256), url: location.href, text };
        })()
        """;
}
