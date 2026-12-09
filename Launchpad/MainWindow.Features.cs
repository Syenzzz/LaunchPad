using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Launchpad.Core;
using Launchpad.Services;
using Microsoft.Win32;

namespace Launchpad;

public partial class MainWindow
{
    private bool _updatingGeneralControls;
    private IReadOnlyList<LaunchableApp> _installedAppsCatalog = [];
    private readonly HashSet<string> _selectedInstalledIds = new(StringComparer.Ordinal);
    private IReadOnlyList<BrowserBookmarkEntry> _bookmarksCatalog = [];
    private readonly HashSet<string> _selectedBookmarkUrls = new(StringComparer.Ordinal);
    private string _bookmarkBrowserFilter = "All";
    private ReleaseUpdateInfo? _availableUpdate;
    private CancellationTokenSource? _updateCheckCts;
    private System.Windows.Threading.DispatcherTimer? _periodicUpdateTimer;

    private void AppsSection_Click(object sender, RoutedEventArgs e)
    {
        if (!_showingWebSection) return;
        _showingWebSection = false;
        _state.SetEditing(false);
        RenderTiles(resetPage: true);
    }

    private void WebSection_Click(object sender, RoutedEventArgs e)
    {
        if (_showingWebSection) return;
        _showingWebSection = true;
        _state.SetEditing(false);
        RenderTiles(resetPage: true);
    }

    private bool IsWebLayoutItem(LayoutItem item)
    {
        if (item.Kind == LayoutItemKind.App)
        {
            return _appsById.TryGetValue(item.Id, out var app) && AppImportService.IsWebUrl(app.ParsingName);
        }

        return item.Children.Count > 0 && item.Children.All(child =>
            _appsById.TryGetValue(child.Id, out var app) && AppImportService.IsWebUrl(app.ParsingName));
    }

    private List<LayoutItem> GetSectionRootItems() =>
        _layout.Items.Where(item => IsWebLayoutItem(item) == _showingWebSection).ToList();

    private void UpdateSectionTabStyles()
    {
        if (AppsSectionButton is null || WebSectionButton is null) return;
        var selected = (Brush)FindResource("SelectedControl");
        var primary = (Brush)FindResource("TextPrimary");
        var secondary = (Brush)FindResource("TextSecondary");

        AppsSectionButton.Background = !_showingWebSection ? selected : Brushes.Transparent;
        AppsSectionButton.Foreground = !_showingWebSection ? primary : secondary;
        AppsSectionButton.FontWeight = !_showingWebSection ? FontWeights.SemiBold : FontWeights.Normal;

        WebSectionButton.Background = _showingWebSection ? selected : Brushes.Transparent;
        WebSectionButton.Foreground = _showingWebSection ? primary : secondary;
        WebSectionButton.FontWeight = _showingWebSection ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void StartBrowserBridge()
    {
        if (_browserBridge is not null) return;
        _browserBridge = new LocalBrowserBridge(
            HandleBrowserUrlExists,
            HandleBrowserCheckUrls,
            HandleBrowserImportUrl,
            HandleBrowserImportBatch);
        _browserBridge.Start();
    }

    private bool HandleBrowserUrlExists(string rawUrl)
    {
        var candidate = AppImportService.CreateAppFromUrl(rawUrl);
        if (candidate is null) return false;
        return Dispatcher.Invoke(() => _webUrls.Contains(candidate.ParsingName));
    }

    private IReadOnlyList<string> HandleBrowserCheckUrls(IReadOnlyList<string> urls)
    {
        return Dispatcher.Invoke(() =>
        {
            var existing = new List<string>();
            foreach (var raw in urls)
            {
                var candidate = AppImportService.CreateAppFromUrl(raw);
                if (candidate is not null && _webUrls.Contains(candidate.ParsingName))
                {
                    existing.Add(raw);
                }
            }
            return (IReadOnlyList<string>)existing;
        });
    }

    private (int Added, int Skipped, string Message) HandleBrowserImportBatch(IReadOnlyList<BrowserImportItem> items, bool groupByFolder)
    {
        return Dispatcher.Invoke(() =>
        {
            var result = ImportWebBookmarks(items, groupByFolder);
            if (result.Added > 0)
            {
                ShowNotice(result.Message);
            }
            return result;
        });
    }

    private (int Added, int Skipped, string Message) ImportWebBookmarks(IReadOnlyList<BrowserImportItem> items, bool groupByFolder)
    {
        var addedApps = new List<(LaunchableApp App, string? Folder)>();
        var seenUrls = new HashSet<string>(_webUrls, StringComparer.Ordinal);
        var skipped = 0;

        foreach (var item in items)
        {
            var app = AppImportService.CreateAppFromUrl(item.Url, item.Title);
            if (app is null)
            {
                skipped++;
                continue;
            }

            if (AppImportService.IsWebUrl(item.Favicon))
            {
                app = app with { IconSource = item.Favicon!.Trim() };
            }

            if (!seenUrls.Add(app.ParsingName))
            {
                skipped++;
                continue;
            }

            var folderName = string.IsNullOrWhiteSpace(item.Folder) ? null : item.Folder.Trim();
            if (folderName is "收藏夹栏" or "书签栏" or "Bookmarks bar" or "Favorites bar" or "其他收藏夹" or "其他书签" or "Other bookmarks")
            {
                folderName = null;
            }

            addedApps.Add((app, folderName));
        }

        if (addedApps.Count == 0)
        {
            return (0, skipped, "所选网址已在启动台中");
        }

        CommitApps(_layout.ManualApps.Concat(addedApps.Select(x => x.App)).ToList());

        if (groupByFolder)
        {
            var groups = addedApps
                .Where(x => !string.IsNullOrWhiteSpace(x.Folder))
                .GroupBy(x => x.Folder!, StringComparer.Ordinal);

            var layoutChanged = false;
            foreach (var group in groups)
            {
                var folderTitle = group.Key;
                var ids = group.Select(x => x.App.Id).ToList();
                var existingFolder = _layout.Items.FirstOrDefault(item =>
                    item.Kind == LayoutItemKind.Folder
                    && string.Equals(item.Title, folderTitle, StringComparison.Ordinal)
                    && IsWebLayoutItem(item));

                if (existingFolder is not null)
                {
                    foreach (var id in ids)
                    {
                        if (LayoutEditor.MoveApp(_layout, id, existingFolder.Id, intoFolder: true))
                        {
                            layoutChanged = true;
                        }
                    }
                }
                else if (ids.Count >= 2)
                {
                    if (LayoutEditor.MoveApp(_layout, ids[1], ids[0], intoFolder: true))
                    {
                        layoutChanged = true;
                        var createdFolder = _layout.Items.FirstOrDefault(item =>
                            item.Kind == LayoutItemKind.Folder
                            && item.Children.Any(c => c.Id == ids[0]));
                        if (createdFolder is not null)
                        {
                            createdFolder.Title = folderTitle;
                            foreach (var id in ids.Skip(2))
                            {
                                LayoutEditor.MoveApp(_layout, id, createdFolder.Id, intoFolder: true);
                            }
                        }
                    }
                }
            }

            if (layoutChanged)
            {
                SaveLayout();
                RenderTiles();
            }
        }

        var message = skipped > 0
            ? $"已导入 {addedApps.Count} 个网址（跳过 {skipped} 个已存在）"
            : $"已导入 {addedApps.Count} 个网址";
        return (addedApps.Count, skipped, message);
    }

    private static bool TryExtractDroppedUrl(IDataObject data, out string url, out string? title)
    {
        url = "";
        title = null;

        try
        {
            if (data.GetDataPresent("UniformResourceLocatorW") && data.GetData("UniformResourceLocatorW") is MemoryStream wideStream)
            {
                var raw = Encoding.Unicode.GetString(wideStream.ToArray()).TrimEnd('\0').Trim();
                if (AppImportService.IsWebUrl(raw))
                {
                    url = raw;
                }
            }
            else if (data.GetDataPresent("UniformResourceLocator") && data.GetData("UniformResourceLocator") is MemoryStream ansiStream)
            {
                var raw = Encoding.Default.GetString(ansiStream.ToArray()).TrimEnd('\0').Trim();
                if (AppImportService.IsWebUrl(raw))
                {
                    url = raw;
                }
            }

            if (string.IsNullOrEmpty(url))
            {
                var text = data.GetDataPresent(DataFormats.UnicodeText)
                    ? data.GetData(DataFormats.UnicodeText) as string
                    : data.GetDataPresent(DataFormats.Text)
                        ? data.GetData(DataFormats.Text) as string
                        : null;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
                    if (AppImportService.IsWebUrl(firstLine))
                    {
                        url = firstLine!;
                    }
                }
            }

            if (string.IsNullOrEmpty(url))
            {
                return false;
            }

            // Try to extract bookmark title from Chromium FileGroupDescriptorW (e.g. "GitHub.url")
            if (data.GetDataPresent("FileGroupDescriptorW") && data.GetData("FileGroupDescriptorW") is MemoryStream fgd)
            {
                var bytes = fgd.ToArray();
                // FILEGROUPDESCRIPTORW: 4-byte count + FILEDESCRIPTORW (cFileName starts at offset 4 + 72 = 76, 260 WCHARs)
                if (bytes.Length >= 76 + 4)
                {
                    var nameBytesLen = Math.Min(520, bytes.Length - 76);
                    var fileName = Encoding.Unicode.GetString(bytes, 76, nameBytesLen);
                    var nullIdx = fileName.IndexOf('\0');
                    if (nullIdx >= 0) fileName = fileName[..nullIdx];
                    fileName = fileName.Trim();
                    if (fileName.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    {
                        fileName = fileName[..^4].Trim();
                    }
                    if (!string.IsNullOrWhiteSpace(fileName))
                    {
                        title = fileName;
                    }
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task OpenBookmarksOverlayAsync()
    {
        _state.HasOverlay = true;
        _selectedBookmarkUrls.Clear();
        _bookmarkBrowserFilter = "All";
        BookmarksSearchBox.Text = "";
        BookmarksList.Children.Clear();
        BookmarksCount.Text = "正在读取 Edge / Chrome 收藏夹…";
        BookmarksSelectionHint.Text = "";
        ConfirmBookmarksButton.IsEnabled = false;
        UpdateBookmarkFilterButtons();
        BookmarksOverlay.Visibility = Visibility.Visible;
        BookmarksSearchBox.Focus();

        try
        {
            _bookmarksCatalog = await BrowserBookmarksProvider.LoadAsync();
            if (BookmarksOverlay.Visibility != Visibility.Visible) return;
            RenderBookmarksList();
        }
        catch (Exception ex)
        {
            BookmarksCount.Text = $"读取失败：{ex.Message}";
        }
    }

    private void BookmarksBrowserFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string filter }) return;
        _bookmarkBrowserFilter = filter;
        UpdateBookmarkFilterButtons();
        RenderBookmarksList();
    }

    private void UpdateBookmarkFilterButtons()
    {
        var selected = (Brush)FindResource("SelectedControl");
        var normal = (Brush)FindResource("ControlSurface");
        BookmarksFilterAll.Background = _bookmarkBrowserFilter == "All" ? selected : normal;
        BookmarksFilterEdge.Background = _bookmarkBrowserFilter == "Edge" ? selected : normal;
        BookmarksFilterChrome.Background = _bookmarkBrowserFilter == "Chrome" ? selected : normal;
    }

    private void BookmarksSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (BookmarksOverlay.Visibility == Visibility.Visible)
        {
            RenderBookmarksList();
        }
    }

    private void RenderBookmarksList()
    {
        BookmarksList.Children.Clear();
        var query = BookmarksSearchBox.Text.Trim();
        var filtered = _bookmarksCatalog.Where(b =>
            (_bookmarkBrowserFilter == "All" || string.Equals(b.Browser, _bookmarkBrowserFilter, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(query)
                || AppSearch.Matches(b.Title, query)
                || AppSearch.Matches(b.FolderName, query)
                || b.Url.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        BookmarksCount.Text = filtered.Count > 0 ? $"共 {filtered.Count} 条收藏" : "未找到可导入的收藏夹";
        var divider = (Brush)FindResource("Divider");
        var secondary = (Brush)FindResource("TextSecondary");

        foreach (var group in filtered.GroupBy(b => (b.Browser, b.FolderName)))
        {
            var groupEntries = group.ToList();
            var selectableInGroup = groupEntries.Where(entry =>
            {
                var candidate = AppImportService.CreateAppFromUrl(entry.Url);
                return candidate is not null && !_webUrls.Contains(candidate.ParsingName);
            }).ToList();

            var headerGrid = new Grid { Margin = new Thickness(0, 10, 0, 4) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var allChecked = selectableInGroup.Count > 0 && selectableInGroup.All(x => _selectedBookmarkUrls.Contains(x.Url));
            var folderCheck = new CheckBox
            {
                IsChecked = allChecked,
                IsEnabled = selectableInGroup.Count > 0,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            folderCheck.Click += (_, _) =>
            {
                var check = folderCheck.IsChecked.GetValueOrDefault();
                foreach (var entry in selectableInGroup)
                {
                    if (check) _selectedBookmarkUrls.Add(entry.Url);
                    else _selectedBookmarkUrls.Remove(entry.Url);
                }
                RenderBookmarksList();
            };
            headerGrid.Children.Add(folderCheck);

            var folderTitle = new TextBlock
            {
                Text = $"{group.Key.FolderName}  ({group.Key.Browser})",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(folderTitle, 1);
            headerGrid.Children.Add(folderTitle);

            var folderCount = new TextBlock
            {
                Text = $"{groupEntries.Count} 项",
                FontSize = 11,
                Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(folderCount, 2);
            headerGrid.Children.Add(folderCount);

            BookmarksList.Children.Add(new Border
            {
                Child = headerGrid,
                Padding = new Thickness(2, 4, 6, 4),
                BorderBrush = divider,
                BorderThickness = new Thickness(0, 0, 0, 1),
            });

            foreach (var entry in groupEntries)
            {
                var candidate = AppImportService.CreateAppFromUrl(entry.Url);
                var alreadyAdded = candidate is not null && _webUrls.Contains(candidate.ParsingName);

                var row = new Grid { Margin = new Thickness(18, 3, 4, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var cb = new CheckBox
                {
                    IsChecked = alreadyAdded || _selectedBookmarkUrls.Contains(entry.Url),
                    IsEnabled = !alreadyAdded,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                cb.Checked += (_, _) => { _selectedBookmarkUrls.Add(entry.Url); UpdateBookmarksSelectionState(); };
                cb.Unchecked += (_, _) => { _selectedBookmarkUrls.Remove(entry.Url); UpdateBookmarksSelectionState(); };
                row.Children.Add(cb);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 8, 2) };
                info.Children.Add(new TextBlock
                {
                    Text = entry.Title,
                    FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Opacity = alreadyAdded ? 0.55 : 1.0,
                });
                info.Children.Add(new TextBlock
                {
                    Text = entry.Url,
                    FontSize = 10,
                    Foreground = secondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Opacity = 0.85,
                });
                Grid.SetColumn(info, 1);
                row.Children.Add(info);

                if (alreadyAdded)
                {
                    var badge = new TextBlock
                    {
                        Text = "已添加",
                        FontSize = 11,
                        Foreground = secondary,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(badge, 2);
                    row.Children.Add(badge);
                }

                var rowBorder = new Border { Child = row, Background = Brushes.Transparent, Padding = new Thickness(2) };
                if (!alreadyAdded)
                {
                    rowBorder.MouseLeftButtonUp += (_, _) => cb.IsChecked = !cb.IsChecked.GetValueOrDefault();
                }
                BookmarksList.Children.Add(rowBorder);
            }
        }

        UpdateBookmarksSelectionState();
    }

    private void UpdateBookmarksSelectionState()
    {
        var count = _selectedBookmarkUrls.Count;
        BookmarksSelectionHint.Text = count > 0 ? $"已选 {count} 项" : "";
        ConfirmBookmarksButton.Content = count > 0 ? $"导入所选 ({count})" : "导入所选";
        ConfirmBookmarksButton.IsEnabled = count > 0;
    }

    private void CancelBookmarks_Click(object sender, RoutedEventArgs e)
    {
        _selectedBookmarkUrls.Clear();
        CloseAction();
    }

    private void ConfirmBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var picked = _bookmarksCatalog
            .Where(b => _selectedBookmarkUrls.Contains(b.Url))
            .GroupBy(b => b.Url, StringComparer.Ordinal)
            .Select(g => g.First())
            .Select(b => new BrowserImportItem(b.Url, b.Title, null, b.FolderName))
            .ToList();

        if (picked.Count == 0)
        {
            CloseAction();
            return;
        }

        var groupByFolder = BookmarksGroupByFolder.IsChecked.GetValueOrDefault(true);
        var result = ImportWebBookmarks(picked, groupByFolder);
        _selectedBookmarkUrls.Clear();
        CloseAction();
        if (_state.Page == LauncherPage.Home)
        {
            _showingWebSection = true;
            RenderTiles(resetPage: true);
        }
        ShowNotice(result.Message);
    }

    private (bool Added, string Message) HandleBrowserImportUrl(string rawUrl, string? title, string? favicon)
    {
        var candidate = AppImportService.CreateAppFromUrl(rawUrl, title);
        if (candidate is null)
        {
            return (false, "网址格式无效");
        }
        if (AppImportService.IsWebUrl(favicon))
        {
            candidate = candidate with { IconSource = favicon!.Trim() };
        }

        return Dispatcher.Invoke(() =>
        {
            if (_webUrls.Contains(candidate.ParsingName))
            {
                return (false, $"“{candidate.Name}”已在启动台中");
            }

            CommitApps(_layout.ManualApps.Concat([candidate]).ToList());
            ShowNotice($"已从浏览器导入“{candidate.Name}”");
            return (true, $"已导入“{candidate.Name}”");
        });
    }

    private async Task LaunchAppAsAdminAsync(LaunchableApp app)
    {
        try
        {
            await _launcher.LaunchAsAdminAsync(app);
            HideLauncher();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowNotice(exception.Message);
        }
    }

    private void OpenAppLocation(LaunchableApp app)
    {
        try
        {
            _launcher.OpenLocation(app);
            HideLauncher();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowNotice(exception.Message);
        }
    }

    private void OpenAddUrlOverlay()
    {
        _state.HasOverlay = true;
        UrlAddressInput.Text = "";
        UrlTitleInput.Text = "";
        UrlErrorText.Text = "";
        UrlErrorText.Visibility = Visibility.Collapsed;
        AddUrlOverlay.Visibility = Visibility.Visible;
        UrlAddressInput.Focus();
    }

    private void CancelUrlOverlay_Click(object sender, RoutedEventArgs e) => CloseAction();

    private void ConfirmAddUrl_Click(object sender, RoutedEventArgs e)
    {
        var app = AppImportService.CreateAppFromUrl(UrlAddressInput.Text, UrlTitleInput.Text);
        if (app is null)
        {
            UrlErrorText.Text = "请输入有效的 http:// 或 https:// 网址。";
            UrlErrorText.Visibility = Visibility.Visible;
            UrlAddressInput.Focus();
            return;
        }

        var added = !_webUrls.Contains(app.ParsingName);
        if (added) CommitApps(_layout.ManualApps.Concat([app]).ToList());
        CloseAction();
        if (_state.Page == LauncherPage.Home)
        {
            _showingWebSection = true;
            RenderTiles(resetPage: true);
        }
        ShowNotice(added ? $"已添加网址“{app.Name}”" : "该网址已在启动台中");
    }

    private async Task OpenInstalledAppsOverlayAsync()
    {
        _state.HasOverlay = true;
        _selectedInstalledIds.Clear();
        InstalledAppsSearchBox.Text = "";
        InstalledAppsList.Children.Clear();
        InstalledAppsCount.Text = "正在读取已安装应用…";
        InstalledAppsSelectionHint.Text = "";
        ConfirmInstalledAppsButton.IsEnabled = false;
        InstalledAppsOverlay.Visibility = Visibility.Visible;
        InstalledAppsSearchBox.Focus();

        try
        {
            _installedAppsCatalog = await InstalledAppsProvider.LoadAsync();
            if (InstalledAppsOverlay.Visibility != Visibility.Visible) return;
            RenderInstalledAppsList();
        }
        catch (Exception ex)
        {
            InstalledAppsCount.Text = $"读取失败：{ex.Message}";
        }
    }

    private void InstalledAppsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (InstalledAppsOverlay.Visibility == Visibility.Visible)
        {
            RenderInstalledAppsList();
        }
    }

    private void RenderInstalledAppsList()
    {
        InstalledAppsList.Children.Clear();
        var query = InstalledAppsSearchBox.Text;
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _installedAppsCatalog
            : AppSearch.Filter(_installedAppsCatalog, query);
        InstalledAppsCount.Text = $"共 {filtered.Count} 个应用";

        var divider = (Brush)FindResource("Divider");
        var secondary = (Brush)FindResource("TextSecondary");

        foreach (var app in filtered)
        {
            var alreadyAdded = _appsById.ContainsKey(app.Id);
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var checkbox = new CheckBox
            {
                IsChecked = alreadyAdded || _selectedInstalledIds.Contains(app.Id),
                IsEnabled = !alreadyAdded,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            checkbox.Checked += (_, _) => { _selectedInstalledIds.Add(app.Id); UpdateInstalledAppsSelectionState(); };
            checkbox.Unchecked += (_, _) => { _selectedInstalledIds.Remove(app.Id); UpdateInstalledAppsSelectionState(); };
            row.Children.Add(checkbox);

            var icon = new Viewbox { Width = 28, Height = 28, Child = CreateAppIcon(app), HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetColumn(icon, 1);
            row.Children.Add(icon);

            var title = new TextBlock
            {
                Text = app.Name,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = alreadyAdded ? 0.55 : 1.0,
            };
            Grid.SetColumn(title, 2);
            row.Children.Add(title);

            if (alreadyAdded)
            {
                var badge = new TextBlock
                {
                    Text = "已添加",
                    FontSize = 11,
                    Foreground = secondary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 4, 0),
                };
                Grid.SetColumn(badge, 3);
                row.Children.Add(badge);
            }

            var container = new Border
            {
                Child = row,
                Padding = new Thickness(4, 4, 4, 6),
                BorderBrush = divider,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Background = Brushes.Transparent,
            };
            if (!alreadyAdded)
            {
                container.MouseLeftButtonUp += (_, _) => checkbox.IsChecked = !checkbox.IsChecked.GetValueOrDefault();
            }
            InstalledAppsList.Children.Add(container);
        }

        UpdateInstalledAppsSelectionState();
    }

    private void UpdateInstalledAppsSelectionState()
    {
        var count = _selectedInstalledIds.Count;
        InstalledAppsSelectionHint.Text = count > 0 ? $"已选择 {count} 个应用" : "勾选要添加的应用";
        ConfirmInstalledAppsButton.Content = count > 0 ? $"导入所选 ({count})" : "导入所选";
        ConfirmInstalledAppsButton.IsEnabled = count > 0;
    }

    private void CancelInstalledApps_Click(object sender, RoutedEventArgs e)
    {
        _selectedInstalledIds.Clear();
        CloseAction();
    }

    private void ConfirmInstalledApps_Click(object sender, RoutedEventArgs e)
    {
        var picked = _installedAppsCatalog.Where(a => _selectedInstalledIds.Contains(a.Id)).ToList();
        if (picked.Count == 0)
        {
            CloseAction();
            return;
        }

        var before = _layout.ManualApps.Count;
        CommitApps(_layout.ManualApps.Concat(picked).ToList());
        _selectedInstalledIds.Clear();
        CloseAction();
        ShowNotice($"已导入 {_layout.ManualApps.Count - before} 个应用");
    }

    private void GeneralTab_Click(object sender, RoutedEventArgs e) => OpenSettings(LauncherPage.General);

    private void RefreshGeneralSettings()
    {
        if (EnableStartupCheckBox is null) return;
        _updatingGeneralControls = true;
        try
        {
            EnableStartupCheckBox.IsChecked = StartupRegistration.IsEnabled();
            var selected = (Brush)FindResource("SelectedControl");
            var normal = (Brush)FindResource("ControlSurface");

            ThemeSystemButton.Background = _layout.ThemeMode == "System" ? selected : normal;
            ThemeDarkButton.Background = _layout.ThemeMode == "Dark" ? selected : normal;
            ThemeLightButton.Background = _layout.ThemeMode == "Light" ? selected : normal;

            GridRelaxedButton.Background = _layout.GridDensity == "Relaxed" ? selected : normal;
            GridDefaultButton.Background = _layout.GridDensity == "Default" ? selected : normal;
            GridCompactButton.Background = _layout.GridDensity == "Compact" ? selected : normal;

            BrowserBridgeStatus.Text = _browserBridge is { IsRunning: true }
                ? $"浏览器同步已就绪（127.0.0.1:{LocalBrowserBridge.Port}），支持 Edge 与 Chrome 插件导入网址"
                : "浏览器同步未启动（端口被占用）";
            if (CurrentVersionText is not null)
            {
                CurrentVersionText.Text = $"LaunchPad v{UpdateChecker.CurrentVersion}";
            }
        }
        finally
        {
            _updatingGeneralControls = false;
        }
    }

    private void StartBackgroundUpdateCheck()
    {
        if (_updateCheckCts is not null) return;
        _updateCheckCts = new CancellationTokenSource();
        var token = _updateCheckCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                await RunUpdateCheckAsync(manual: false, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }, token);

        _periodicUpdateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(24) };
        _periodicUpdateTimer.Tick += (_, _) =>
        {
            if (_updateCheckCts is { IsCancellationRequested: false })
            {
                _ = RunUpdateCheckAsync(manual: false, _updateCheckCts.Token);
            }
        };
        _periodicUpdateTimer.Start();
    }

    private void StopBackgroundUpdateCheck()
    {
        _periodicUpdateTimer?.Stop();
        _periodicUpdateTimer = null;
        _updateCheckCts?.Cancel();
        _updateCheckCts?.Dispose();
        _updateCheckCts = null;
    }

    private async Task RunUpdateCheckAsync(bool manual, CancellationToken token)
    {
        var (update, error) = await UpdateChecker.CheckLatestAsync(token).ConfigureAwait(false);
        if (_disposed || token.IsCancellationRequested) return;

        await Dispatcher.InvokeAsync(() =>
        {
            if (CheckUpdateButton is not null)
            {
                CheckUpdateButton.IsEnabled = true;
                CheckUpdateButton.Content = "检查更新";
            }

            if (error is not null)
            {
                if (manual)
                {
                    if (UpdateCheckStatus is not null) UpdateCheckStatus.Text = error;
                    ShowNotice(error);
                }
                return;
            }

            if (update is null)
            {
                _availableUpdate = null;
                UpdateBanner.Visibility = Visibility.Collapsed;
                if (manual)
                {
                    var text = $"当前已是最新版本（v{UpdateChecker.CurrentVersion}）";
                    if (UpdateCheckStatus is not null) UpdateCheckStatus.Text = text;
                    ShowNotice(text);
                }
                return;
            }

            _availableUpdate = update;
            var isSkipped = !manual && string.Equals(_layout.SkippedUpdateVersion, update.VersionTag, StringComparison.OrdinalIgnoreCase);
            if (!isSkipped)
            {
                UpdateBannerText.Text = $"发现新版本 {update.VersionTag}";
                UpdateBanner.Visibility = Visibility.Visible;
            }

            if (UpdateCheckStatus is not null)
            {
                UpdateCheckStatus.Text = $"发现新版本 {update.VersionTag}";
            }

            if (manual)
            {
                ShowUpdateOverlay(update);
            }
        });
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = "检查中…";
        UpdateCheckStatus.Text = "正在从 GitHub 检查最新版本…";
        var token = _updateCheckCts?.Token ?? CancellationToken.None;
        await RunUpdateCheckAsync(manual: true, token);
    }

    private void OpenUpdateOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is { } update)
        {
            ShowUpdateOverlay(update);
        }
    }

    private void ShowUpdateOverlay(ReleaseUpdateInfo update)
    {
        _state.HasOverlay = true;
        UpdateOverlayTitle.Text = update.Title;
        UpdateOverlaySubtitle.Text = $"当前版本 v{UpdateChecker.CurrentVersion} → 最新版本 {update.VersionTag}";
        UpdateOverlayNotes.Text = string.IsNullOrWhiteSpace(update.ReleaseNotes)
            ? "点击“前往下载”获取最新便携版压缩包，解压覆盖原目录即可保留所有配置。"
            : update.ReleaseNotes;
        UpdateOverlay.Visibility = Visibility.Visible;
    }

    private void DismissUpdateBanner_Click(object sender, RoutedEventArgs e)
    {
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private void CloseUpdateOverlay_Click(object sender, RoutedEventArgs e) => CloseAction();

    private void SkipUpdateVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is { } update)
        {
            _layout.SkippedUpdateVersion = update.VersionTag;
            SaveLayout();
        }
        UpdateBanner.Visibility = Visibility.Collapsed;
        CloseAction();
    }

    private void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        var target = _availableUpdate?.ReleasePageUrl ?? "https://github.com/Syenzzz/LaunchPad/releases/latest";
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            CloseAction();
            HideLauncher();
        }
        catch (Exception ex)
        {
            ShowNotice($"无法打开下载页面：{ex.Message}");
        }
    }

    private void EnableStartup_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingGeneralControls) return;
        var enable = EnableStartupCheckBox.IsChecked.GetValueOrDefault();
        var error = StartupRegistration.SetEnabled(enable);
        if (error is not null)
        {
            ShowNotice(error);
            RefreshGeneralSettings();
            return;
        }

        ShowNotice(enable ? "已开启登录 Windows 时自动启动" : "已关闭开机自动启动");
    }

    private void ThemeMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode } || _layout.ThemeMode == mode) return;
        _layout.ThemeMode = mode;
        SaveLayout();
        ApplyBackdrop();
    }

    private void GridDensity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string density } || _layout.GridDensity == density) return;
        _layout.GridDensity = density;
        SaveLayout();
        _homeTilesDirty = true;
        RefreshGeneralSettings();
        ShowNotice($"网格密度已切换为 {((Button)sender).Content}");
    }

    private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_dataDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowNotice($"无法打开配置目录：{ex.Message}");
        }
    }

    private void ExportLayout_Click(object sender, RoutedEventArgs e)
    {
        _modalOperation = true;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出 LaunchPad 布局备份",
                Filter = "LaunchPad 备份 (*.json)|*.json",
                FileName = $"launchpad-backup-{DateTime.Now:yyyyMMdd}.json",
            };
            if (dialog.ShowDialog(this) != true) return;
            var json = JsonSerializer.Serialize(_layout, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json);
            ShowNotice("布局备份已导出");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowNotice($"导出失败：{ex.Message}");
        }
        finally
        {
            _modalOperation = false;
            Activate();
        }
    }

    private void ImportLayout_Click(object sender, RoutedEventArgs e)
    {
        _modalOperation = true;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入 LaunchPad 布局备份",
                Filter = "LaunchPad 备份 (*.json)|*.json",
            };
            if (dialog.ShowDialog(this) != true) return;
            ImportLayout(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowNotice($"导入失败：{ex.Message}");
        }
        finally
        {
            _modalOperation = false;
            Activate();
        }
    }

    private void ImportLayout(string path)
    {
        using var stream = File.OpenRead(path);
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(nameof(LayoutDocument.Items), out var items) || items.ValueKind != JsonValueKind.Array
            || !root.TryGetProperty(nameof(LayoutDocument.ManualApps), out var apps) || apps.ValueKind != JsonValueKind.Array)
        {
            ShowNotice("备份文件格式无效");
            return;
        }

        var loaded = root.Deserialize<LayoutDocument>()!;
        if (loaded.ManualApps.Any(app => app is null || string.IsNullOrWhiteSpace(app.Id)
            || string.IsNullOrWhiteSpace(app.Name) || string.IsNullOrWhiteSpace(app.ParsingName)))
        {
            ShowNotice("备份文件格式无效");
            return;
        }

        loaded.Version = Math.Max(2, loaded.Version);
        if (!root.TryGetProperty(nameof(LayoutDocument.Hotkey), out _) || loaded.Hotkey is null)
            loaded.Hotkey = _layout.Hotkey;
        loaded.ThemeMode = string.IsNullOrWhiteSpace(loaded.ThemeMode) ? "System" : loaded.ThemeMode;
        loaded.GridDensity = string.IsNullOrWhiteSpace(loaded.GridDensity) ? "Default" : loaded.GridDensity;
        LayoutEditor.SyncManualApps(loaded, loaded.ManualApps);

        var hotkeyChanged = !string.Equals(loaded.Hotkey, _layout.Hotkey, StringComparison.Ordinal);
        if (hotkeyChanged && _hotkey?.TryChange(loaded.Hotkey) is { } error)
        {
            ShowNotice($"导入失败：{error}");
            return;
        }

        try
        {
            _store.Save(loaded);
        }
        catch
        {
            if (hotkeyChanged) _hotkey?.TryChange(_layout.Hotkey);
            throw;
        }

        _layout = loaded;
        IndexManualApps();
        _managedAppsDirty = true;
        _homeTilesDirty = true;
        ApplyBackdrop();
        ShowNotice($"已导入备份，共 {_layout.ManualApps.Count} 个项目");
    }

    private void OpenExtensionFolder_Click(object sender, RoutedEventArgs e)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "browser-extension"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "browser-extension")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "browser-extension")),
        };
        var folder = candidates.FirstOrDefault(Directory.Exists);
        if (folder is null)
        {
            ShowNotice("未找到 browser-extension 文件夹");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowNotice($"无法打开插件目录：{ex.Message}");
        }
    }
}
