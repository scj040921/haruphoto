using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace PhotoAlbum;

public sealed partial class MainWindow
{
    private enum LibrarySection { Gallery, Statistics, Organize }
    private bool _synchronizingLibraryNavigation;
    private LibrarySection? _visibleLibrarySection;
    private Storyboard? _librarySectionAnimation;
    private PhotoItem? _locatedGalleryPhoto;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _locateHighlightTimer;

    private bool CanLocatePreviewInGallery => !_windowClosing &&
        PreviewOverlay.Visibility == Visibility.Visible && GallerySurface.Visibility == Visibility.Visible &&
        MapOverlay.Visibility != Visibility.Visible && _mapPreviewRestore == null &&
        _previewIndex >= 0 && _previewIndex < _currentView.Count;

    private void PreviewLocateInGallery_Click(object sender, RoutedEventArgs e)
    {
        if (!CanLocatePreviewInGallery) return;
        var photo = _currentView[_previewIndex];
        var page = _previewIndex / PageSize;
        var indexOnPage = _previewIndex % PageSize;
        StopGalleryWheel();
        if (page != _currentPage)
        {
            _currentPage = page;
            RenderCurrentPage();
        }

        var card = PhotoGrid.GetOrCreateElement(indexOnPage);
        card.UpdateLayout();
        // Align the card just below the floating gallery toolbar.
        var top = card.TransformToVisual(PhotoGrid).TransformPoint(new Windows.Foundation.Point()).Y;
        MainScroll.ChangeView(null, Math.Clamp(top, 0, MainScroll.ScrollableHeight), null, true);

        if (_locatedGalleryPhoto != null) _locatedGalleryPhoto.LocateHighlightOpacity = 0;
        _locatedGalleryPhoto = photo;
        photo.LocateHighlightOpacity = 1;
        if (_locateHighlightTimer == null)
        {
            _locateHighlightTimer = DispatcherQueue.CreateTimer();
            _locateHighlightTimer.IsRepeating = false;
            _locateHighlightTimer.Interval = TimeSpan.FromSeconds(3);
            _locateHighlightTimer.Tick += (_, _) =>
            {
                if (_locatedGalleryPhoto != null) _locatedGalleryPhoto.LocateHighlightOpacity = 0;
                _locatedGalleryPhoto = null;
            };
        }
        _locateHighlightTimer.Stop();
        _locateHighlightTimer.Start();
        StatusText.Text = $"已定位到 {photo.Filename}";
        ClosePreview();
    }

    // 将图库顶栏、照片和底栏作为一个页面切换，避免其他页面与图库工具交叉显示。
    private void ShowLibrarySection(LibrarySection section)
    {
        var changed = _visibleLibrarySection.HasValue && _visibleLibrarySection != section;
        _visibleLibrarySection = section;
        _librarySectionAnimation?.Stop();
        GallerySurface.Opacity = StatsScroll.Opacity = OrganizeScroll.Opacity = 1;
        GallerySurface.RenderTransform = StatsScroll.RenderTransform = OrganizeScroll.RenderTransform = null;
        var gallery = section == LibrarySection.Gallery;
        GallerySurface.Visibility = gallery ? Visibility.Visible : Visibility.Collapsed;
        MainScroll.Visibility = gallery ? Visibility.Visible : Visibility.Collapsed;
        StatsScroll.Visibility = section == LibrarySection.Statistics ? Visibility.Visible : Visibility.Collapsed;
        OrganizeScroll.Visibility = section == LibrarySection.Organize ? Visibility.Visible : Visibility.Collapsed;
        if (changed && MotionEnabled)
        {
            UIElement target = section switch { LibrarySection.Statistics => StatsScroll, LibrarySection.Organize => OrganizeScroll, _ => GallerySurface };
            target.Opacity = .82;
            var fade = new DoubleAnimation { From = .82, To = 1, Duration = TimeSpan.FromMilliseconds(Math.Clamp(_settings.AnimationDurationMs * .6, 100, 220)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(fade, target); Storyboard.SetTargetProperty(fade, "Opacity");
            _librarySectionAnimation = new Storyboard(); _librarySectionAnimation.Children.Add(fade);
            if (_settings.InterfaceStyle == 1 && target is FrameworkElement surface)
            {
                var translate = new TranslateTransform { Y = 8 };
                surface.RenderTransform = translate;
                var slide = new DoubleAnimation { From = 8, To = 0, Duration = TimeSpan.FromMilliseconds(Math.Clamp(_settings.AnimationDurationMs * .7, 120, 240)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(slide, translate); Storyboard.SetTargetProperty(slide, "Y");
                _librarySectionAnimation.Children.Add(slide);
            }
            _librarySectionAnimation.Begin();
        }
        PageInfoButton.Flyout.Hide();
        FilterMenuButton.Flyout.Hide();
        if (!gallery) EmptyState.Visibility = Visibility.Collapsed;
        else if ((NavView.SelectedItem as NavigationViewItem)?.Tag is "Stats" or "Organize")
        {
            // 整理结果属于图库；只同步侧栏高亮，不触发导航事件清掉刚选好的筛选。
            _synchronizingLibraryNavigation = true;
            try { NavView.SelectedItem = NavView.MenuItems.OfType<NavigationViewItem>().First(i => i.Tag as string == "All"); }
            finally { _synchronizingLibraryNavigation = false; }
        }
    }

    private void UpdateLibraryHeading()
    {
        GalleryTitleText.Text = !string.IsNullOrEmpty(_categoryFilter)
            ? (_categoryFilter == "__UNCATEGORIZED__" ? "未分类" : _categoryFilter)
            : !string.IsNullOrEmpty(_timelineFilter) ? _timelineFilter
            : _favoritesOnly ? "收藏" : "所有照片";
        LibraryNameText.Text = $"{_currentView.Count:N0} 张照片";
    }

    private void GalleryHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ArrangeLibraryHeader(e.NewSize.Width);
        // 只为第一屏预留顶栏的实际高度；滚动时照片可继续从悬浮顶栏下方经过。
        if (GalleryContentGrid != null && e.NewSize.Height > 0)
        {
            var inset = Math.Ceiling(TopBarOverlay.Margin.Top + e.NewSize.Height + TopBarOverlay.Margin.Bottom);
            if (Math.Abs(GalleryContentGrid.Margin.Top - inset) > 0.5)
                GalleryContentGrid.Margin = new Thickness(0, inset, 0, 0);
        }
    }

    // Application.Resources 的直接查找跟随应用主题，可能与窗口单独选择的深浅色不同。
    // 代码生成的卡片显式读取当前窗口对应的调色板；XAML 仍使用 ThemeResource。
    private Brush LibraryThemeBrush(string key)
    {
        if (_settings.InterfaceStyle == 1)
        {
            return key switch
            {
                "LibraryPrimaryTextBrush" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 242, 239, 230)),
                "LibrarySecondaryTextBrush" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 177, 175, 164)),
                "LibraryHairlineBrush" => new SolidColorBrush(Windows.UI.Color.FromArgb(48, 229, 223, 205)),
                "LibraryCardBrush" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 26, 27, 25)),
                "LibraryControlBrush" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 38, 39, 36)),
                _ => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 170, 112)),
            };
        }
        var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[IsDark() ? "Dark" : "Light"];
        return (Brush)palette[key];
    }

    private Brush LibraryChartBrush()
    {
        var color = _settings.GetAccentColor();
        if (IsDark()) color = Windows.UI.Color.FromArgb(255,
            (byte)(color.R * 0.55 + 255 * 0.45), (byte)(color.G * 0.55 + 255 * 0.45), (byte)(color.B * 0.55 + 255 * 0.45));
        return new SolidColorBrush(color);
    }

    private void ArrangeLibraryHeader(double width)
    {
        if (GalleryFilters == null || SearchBox == null || width <= 0) return;
        var singleLine = width >= (_settings.InterfaceStyle == 1 ? 1000 : 860);
        var compact = width < 520;
        var stackedSearch = width < 580;
        Grid.SetColumnSpan(HeaderTitleRow, singleLine ? 1 : 2);
        Grid.SetRow(HeaderControlRow, singleLine ? 0 : 1);
        Grid.SetColumn(HeaderControlRow, singleLine ? 1 : 0);
        Grid.SetColumnSpan(HeaderControlRow, singleLine ? 1 : 2);
        HeaderTitleRow.Margin = singleLine ? new Thickness(16, 10, 12, 10) : new Thickness(16, 10, 16, 0);
        HeaderControlRow.Margin = singleLine ? new Thickness(0, 10, 16, 10) : new Thickness(16, 6, 16, 10);
        HeaderControlRow.VerticalAlignment = VerticalAlignment.Center;
        HeaderTitleRow.RowSpacing = stackedSearch ? 12 : 0;
        HeaderControlRow.RowSpacing = compact ? 12 : 0;
        Grid.SetRow(SearchBox, stackedSearch ? 1 : 0);
        Grid.SetColumn(SearchBox, stackedSearch ? 0 : 1);
        Grid.SetColumnSpan(SearchBox, stackedSearch ? 2 : 1);
        Grid.SetRow(SearchGlyph, stackedSearch ? 1 : 0);
        Grid.SetColumn(SearchGlyph, stackedSearch ? 0 : 1);
        Grid.SetColumnSpan(SearchGlyph, stackedSearch ? 2 : 1);
        SearchBox.Width = stackedSearch ? double.NaN : singleLine ? 224 : 280;
        SearchBox.HorizontalAlignment = HorizontalAlignment.Stretch;

        Grid.SetColumnSpan(GalleryFilters, compact ? 2 : 1);
        Grid.SetRow(PaginationGroup, compact ? 1 : 0);
        Grid.SetColumn(PaginationGroup, compact ? 0 : 1);
        Grid.SetColumnSpan(PaginationGroup, compact ? 2 : 1);
    }

    private void FilterDone_Click(object sender, RoutedEventArgs e) => FilterMenuButton.Flyout.Hide();

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (ReferenceEquals(args.InvokedItemContainer, ExhibitionSettingsNav))
            SettingsButton_Click(sender, new RoutedEventArgs());
    }

    private void ExhibitionCancelImport_Click(object sender, RoutedEventArgs e)
    {
        ExhibitionLibraryFlyout.Hide();
        CancelImport_Click(sender, e);
    }

    private void ExhibitionImportFolder_Click(object sender, RoutedEventArgs e)
    {
        ExhibitionLibraryFlyout.Hide();
        ImportButton_Click(sender, e);
    }

    private void ExhibitionImportFiles_Click(object sender, RoutedEventArgs e)
    {
        ExhibitionLibraryFlyout.Hide();
        ImportFiles_Click(sender, e);
    }

    private void ExhibitionSettings_Click(object sender, RoutedEventArgs e)
    {
        ExhibitionLibraryFlyout.Hide();
        SettingsButton_Click(sender, e);
    }

    private void StatsPanel_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeStatsCards(e.NewSize.Width);

    private void OrganizePanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (OrganizePanel.ColumnDefinitions.Count < 2) return;
        var stacked = e.NewSize.Width < 920;
        OrganizePanel.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(310);
        OrganizePanel.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(OrganizeFeature, 1);
        Grid.SetColumn(OrganizeFeature, 0);
        Grid.SetRow(OrganizeListPanel, stacked ? 2 : 1);
        Grid.SetColumn(OrganizeListPanel, stacked ? 0 : 1);
        OrganizeFeature.Width = stacked ? double.NaN : 310;
    }

    private void ArrangeStatsCards(double width)
    {
        var columns = width > 0 && width < 600 ? 2 : 3;
        StatsGrid.ColumnDefinitions[2].Width = columns == 2 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        for (var i = 0; i < StatsGrid.Children.Count; i++)
        {
            Grid.SetRow((FrameworkElement)StatsGrid.Children[i], i / columns);
            Grid.SetColumn((FrameworkElement)StatsGrid.Children[i], i % columns);
            if (StatsGrid.Children[i] is Border card)
                card.BorderThickness = _settings.InterfaceStyle == 1
                    ? new Thickness(0, 0, 1, 1)
                    : new Thickness(0, 0, 0, i / columns < (StatsGrid.Children.Count - 1) / columns ? 1 : 0);
        }
        if (StatsChartsLayout != null && StatsChartsLayout.ColumnDefinitions.Count > 1)
        {
            var stacked = width is > 0 and < 900;
            StatsChartsLayout.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(1.2, GridUnitType.Star);
            StatsChartsLayout.ColumnDefinitions[1].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(.8, GridUnitType.Star);
            if (StatsChartsLayout.Children.Count >= 2)
            {
                Grid.SetColumn((FrameworkElement)StatsChartsLayout.Children[0], 0);
                Grid.SetRow((FrameworkElement)StatsChartsLayout.Children[0], 0);
                Grid.SetColumn((FrameworkElement)StatsChartsLayout.Children[1], stacked ? 0 : 1);
                Grid.SetRow((FrameworkElement)StatsChartsLayout.Children[1], stacked ? 1 : 0);
            }
        }
    }
}
