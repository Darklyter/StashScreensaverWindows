using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using StashScreensaver.Config;
using StashScreensaver.Core;

namespace StashScreensaver.Settings;

/// <summary>
/// Settings dialog (opened via /c or no args). Card-grouped, two-column layout with styled
/// inputs, per-field tooltips, and a sticky action footer. Built in code (no XAML files) to keep
/// the project self-contained; visual styles come from an in-code resource dictionary.
/// </summary>
public class ConfigWindow : Window
{
    private readonly AppConfig _config;
    private readonly IntPtr _ownerHwnd;
    private readonly StashClient _testClient = new(); // one client for all Test Connection clicks

    private readonly TextBox _address;
    private readonly TextBox _port;
    private readonly TextBox _apiKey;
    private readonly TextBlock _testResult;
    private readonly TextBox _retrieveCount;
    private readonly TextBox _portraitPercent;
    private readonly TextBox _scaleVariance;
    private readonly TextBox _targetCoverage;
    private readonly TextBox _refreshDelay;
    private readonly TextBox _delayVariance;
    private readonly TextBox _maxMonitors;
    private readonly TextBox _includedTags;
    private readonly TextBox _excludedTags;
    private readonly TextBox _includedStudios;
    private readonly CheckBox _includeChildStudios;
    private readonly CheckBox _debugOverlay;
    private readonly CheckBox _useGalleryMetadata;
    private readonly CheckBox _kenBurns;
    private readonly CheckBox _enableMarkers;
    private readonly TextBox _maxVideos;
    private readonly TextBox _cacheSize;
    private readonly TextBlock _cacheInfo;
    private readonly TextBox _customHex;

    private readonly Dictionary<string, RadioButton> _orientation = new();
    private readonly Dictionary<string, RadioButton> _bgColor = new();

    private readonly StackPanel _criteriaPanel = new();
    private readonly List<CriterionRow> _criteriaRows = new();

    private const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <SolidColorBrush x:Key='Card' Color='#FFFFFF'/>
  <SolidColorBrush x:Key='Line' Color='#E2E6EC'/>
  <SolidColorBrush x:Key='Text' Color='#1F2430'/>
  <SolidColorBrush x:Key='Muted' Color='#727A88'/>
  <SolidColorBrush x:Key='Accent' Color='#4F6BED'/>
  <SolidColorBrush x:Key='AccentHover' Color='#3E59D6'/>
  <SolidColorBrush x:Key='InputBorder' Color='#CDD3DC'/>
  <SolidColorBrush x:Key='HoverBg' Color='#F3F5F8'/>

  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Height' Value='30'/>
    <Setter Property='Padding' Value='8,0,8,0'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Background' Value='White'/>
    <Setter Property='BorderBrush' Value='{StaticResource InputBorder}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='IsKeyboardFocused' Value='True'>
        <Setter Property='BorderBrush' Value='{StaticResource Accent}'/>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='RadioButton'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Margin' Value='0,0,18,0'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
  </Style>

  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Height' Value='30'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
  </Style>

  <Style x:Key='Section' TargetType='TextBlock'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='FontSize' Value='15'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Margin' Value='0,0,0,12'/>
  </Style>

  <Style x:Key='FieldLabel' TargetType='TextBlock'>
    <Setter Property='Foreground' Value='{StaticResource Muted}'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Margin' Value='0,0,0,4'/>
  </Style>

  <Style x:Key='CardStyle' TargetType='Border'>
    <Setter Property='Background' Value='{StaticResource Card}'/>
    <Setter Property='BorderBrush' Value='{StaticResource Line}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='CornerRadius' Value='10'/>
    <Setter Property='Padding' Value='18'/>
    <Setter Property='Margin' Value='0,0,0,14'/>
  </Style>

  <Style x:Key='Primary' TargetType='Button'>
    <Setter Property='Foreground' Value='White'/>
    <Setter Property='Background' Value='{StaticResource Accent}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Height' Value='34'/>
    <Setter Property='Padding' Value='20,0,20,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='b' Background='{TemplateBinding Background}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='b' Property='Background' Value='{StaticResource AccentHover}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Secondary' TargetType='Button'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='Background' Value='White'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Height' Value='34'/>
    <Setter Property='Padding' Value='16,0,16,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{StaticResource InputBorder}'
                  BorderThickness='1' CornerRadius='6' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='b' Property='Background' Value='{StaticResource HoverBg}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

    public ConfigWindow(IntPtr ownerHwnd = default)
    {
        _ownerHwnd = ownerHwnd;
        _config = ConfigStore.Load();

        Title = "Stash Screensaver Settings";
        Width = 640;
        Height = 820;
        MinWidth = 560;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF5));
        Resources = (ResourceDictionary)XamlReader.Parse(StylesXaml);

        // Tooltips linger longer so they're easy to read.
        ToolTipService.SetShowDuration(this, 30000);

        var content = new StackPanel { Margin = new Thickness(24, 22, 24, 16) };
        content.Children.Add(new TextBlock
        {
            Text = "Stash Screensaver",
            FontSize = 22, FontWeight = FontWeights.Bold,
            Foreground = (Brush)Resources["Text"], Margin = new Thickness(2, 0, 0, 16)
        });

        // ===== Stash Server =====
        var server = NewCard("Stash Server", out var serverBody);
        _address = FullField(serverBody, "Server address", _config.StashAddress,
            "IP address or hostname of your Stash server (e.g. 192.168.1.71).");
        _port = new TextBox { Text = _config.StashPort };
        _apiKey = new TextBox { Text = _config.ApiKey };
        serverBody.Children.Add(Pair(
            Field("Port", _port, "Port your Stash server listens on (default 9999)."),
            Field("API Key (optional)", _apiKey,
                "Optional Stash API key, sent as the 'ApiKey' header. Only needed if your Stash requires authentication; leave blank otherwise.")));
        var testBtn = SecondaryButton("Test Connection");
        testBtn.HorizontalAlignment = HorizontalAlignment.Left;
        testBtn.ToolTip = "Check that the address, port, and API key can reach your Stash server.";
        testBtn.Click += OnTestConnection;
        serverBody.Children.Add(testBtn);
        _testResult = new TextBlock
        {
            Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Resources["Muted"], FontSize = 12
        };
        serverBody.Children.Add(_testResult);
        content.Children.Add(server);

        // ===== Images =====
        var images = NewCard("Images", out var imagesBody);
        imagesBody.Children.Add(LabeledRow("Orientation",
            OrientationRadios("Which image shapes to include: Portrait only, Landscape only, or Both."),
            "Which image shapes to include: Portrait only, Landscape only, or Both."));
        _retrieveCount = new TextBox { Text = _config.RetrieveCount.ToString() };
        _portraitPercent = new TextBox { Text = _config.PortraitPercent.ToString() };
        _scaleVariance = new TextBox { Text = _config.ScaleVariancePercent.ToString() };
        _targetCoverage = new TextBox { Text = _config.TargetCoveragePercent.ToString() };
        imagesBody.Children.Add(Pair(
            Field("Images per batch", _retrieveCount,
                "How many images to pull from Stash per query. Larger = more variety before repeating, but slower to load."),
            Field("Portrait % (when Both)", _portraitPercent,
                "When Orientation is 'Both', the target share of portrait images (the rest are landscape). E.g. 60 = 60% portrait / 40% landscape.")));
        imagesBody.Children.Add(Pair(
            Field("Scale variance (±%)", _scaleVariance,
                "Randomly enlarges or shrinks each image by up to this percent around its baseline size, for a varied look."),
            Field("Target screen coverage (%)", _targetCoverage,
                "How much of each monitor to fill with images. Higher = a denser collage with more images; lower = more empty background.")));
        content.Children.Add(images);

        // ===== Timing =====
        var timing = NewCard("Timing", out var timingBody);
        _refreshDelay = new TextBox { Text = _config.RefreshDelaySeconds.ToString() };
        _delayVariance = new TextBox { Text = _config.DelayVariancePercent.ToString() };
        timingBody.Children.Add(Pair(
            Field("Refresh delay (seconds)", _refreshDelay,
                "Average time each image stays before fading out and moving to a new spot."),
            Field("Delay variance (%)", _delayVariance,
                "Randomly varies each image's refresh time by up to this percent, so images don't all change at once.")));
        content.Children.Add(timing);

        // ===== Display =====
        var display = NewCard("Display", out var displayBody);
        _maxMonitors = new TextBox { Text = _config.MaxMonitors.ToString() };
        _customHex = new TextBox { Text = _config.BgCustomHex, IsEnabled = _config.BgColorType == "other" };
        displayBody.Children.Add(Pair(
            Field("Max monitors (1–4)", _maxMonitors,
                "Maximum number of monitors to use. Each monitor gets its own independent layout."), null));
        displayBody.Children.Add(LabeledRow("Background color",
            BgColorRadios("Backdrop color shown behind the images."),
            "Backdrop color shown behind the images."));
        displayBody.Children.Add(Field("Custom hex (when 'Other')", _customHex,
            "Custom background color as a hex code (e.g. #101820). Used when Background color is 'Other'."));
        _kenBurns = new CheckBox
        {
            Content = "Ken Burns drift (slow zoom while displayed)", IsChecked = _config.KenBurnsEnabled,
            Margin = new Thickness(0, 2, 0, 0),
            ToolTip = "Gently zooms each photo in or out (~5%) over its time on screen for a classic photo-screensaver feel."
        };
        displayBody.Children.Add(_kenBurns);
        content.Children.Add(display);

        // ===== Marker Videos =====
        var markers = NewCard("Marker Videos (optional)", out var markersBody);
        _enableMarkers = new CheckBox
        {
            Content = "Mix in marker preview videos", IsChecked = _config.EnableMarkerVideos,
            ToolTip = "Adds looping Stash scene-marker previews to the collage. Only markers whose preview media was actually generated are used; the app discovers them by scanning your markers in the background (progress persists across sessions)."
        };
        _maxVideos = new TextBox { Text = _config.MaxVideosPerMonitor.ToString() };
        markersBody.Children.Add(_enableMarkers);
        markersBody.Children.Add(new Border { Height = 8 });
        markersBody.Children.Add(Pair(Field("Video slots per monitor (0–4)", _maxVideos,
            "How many looping marker videos each monitor shows alongside the photos."), null));
        content.Children.Add(markers);

        // ===== Cache =====
        var cache = NewCard("Image Cache", out var cacheBody);
        _cacheSize = new TextBox { Text = _config.DiskCacheSizeMB.ToString() };
        cacheBody.Children.Add(Pair(Field("Disk cache size (MB)", _cacheSize,
            "Downloaded images are cached on disk so re-shown images never re-download. Oldest files are pruned past this budget at startup."), null));
        _cacheInfo = new TextBlock { Foreground = Brushes.DimGray, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
        RefreshCacheInfo();
        var clearBtn = SecondaryButton("Clear Cache Now");
        clearBtn.HorizontalAlignment = HorizontalAlignment.Left;
        clearBtn.ToolTip = "Deletes all cached image files immediately. They re-download as needed.";
        clearBtn.Click += (_, _) =>
        {
            long removed = ImageService.ClearCache();
            RefreshCacheInfo();
            _cacheInfo.Text += $"  (cleared {removed / (1024 * 1024)} MB)";
        };
        cacheBody.Children.Add(_cacheInfo);
        cacheBody.Children.Add(clearBtn);
        content.Children.Add(cache);

        // ===== Filters =====
        var filters = NewCard("Filters", out var filtersBody);
        _includedTags = FullField(filtersBody, "Included tag IDs (comma-separated)", _config.IncludedTags,
            "Only show images whose gallery has these Stash tag IDs (numeric, comma-separated). Blank = no tag filter.");
        _excludedTags = FullField(filtersBody, "Excluded tag IDs (comma-separated)", _config.ExcludedTags,
            "Hide images whose gallery has any of these Stash tag IDs (numeric, comma-separated).");
        _includedStudios = FullField(filtersBody, "Included studio IDs (comma-separated)", _config.IncludedStudios,
            "Only show images from these Stash studio IDs (numeric, comma-separated). Blank = all studios.");
        _includeChildStudios = new CheckBox
        {
            Content = "Include child studios", IsChecked = _config.IncludeChildStudios, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Also include images from sub-studios of the included studios."
        };
        _useGalleryMetadata = new CheckBox
        {
            Content = "Also include gallery metadata", IsChecked = _config.UseGalleryMetadata,
            Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Treat gallery metadata as part of each image: the debug overlay merges the gallery's studio/performers/tags, and Performer weighted-pool rows match gallery-level performers. Enable if your library tags at the gallery level (common); disable if performers/tags are attached directly to images."
        };
        var studioRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        studioRow.Children.Add(_includeChildStudios);
        studioRow.Children.Add(_useGalleryMetadata);
        filtersBody.Children.Add(studioRow);
        content.Children.Add(filters);

        // ===== Weighted Pool =====
        var weighted = NewCard("Weighted Pool (optional)", out var weightedBody);
        weightedBody.Children.Add(new TextBlock
        {
            Text = "Each row targets a share of the pool. Weights are independent and may exceed 100%.",
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Resources["Muted"], FontSize = 12,
            Margin = new Thickness(0, 0, 0, 10)
        });
        weightedBody.Children.Add(_criteriaPanel);
        foreach (var c in _config.WeightedCriteria) AddCriterionRow(c);
        var addBtn = SecondaryButton("+ Add Criterion");
        addBtn.HorizontalAlignment = HorizontalAlignment.Left;
        addBtn.Margin = new Thickness(0, 4, 0, 0);
        addBtn.ToolTip = "Add a weighted criterion to bias the pool toward a Tag, Performer, or Studio by a target percentage.";
        addBtn.Click += (_, _) => AddCriterionRow(new WeightedCriterion());
        weightedBody.Children.Add(addBtn);
        content.Children.Add(weighted);

        // ===== Debug =====
        var debug = NewCard("Debug", out var debugBody);
        _debugOverlay = new CheckBox
        {
            Content = "Show image info overlay", IsChecked = _config.DebugOverlay,
            ToolTip = "Overlay each image with its Stash metadata (name, image ID, studio, performers, tags) for troubleshooting."
        };
        debugBody.Children.Add(_debugOverlay);
        content.Children.Add(debug);

        // ---- sticky footer ----
        var footer = BuildFooter();

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
        Grid.SetRow(scroll, 0);
        Grid.SetRow(footer, 1);
        layout.Children.Add(scroll);
        layout.Children.Add(footer);
        Content = layout;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // When launched via /c:HWND from the Screen Saver dialog, own that dialog so this
        // window stays in front of it (WPF cannot take a raw HWND owner directly).
        if (_ownerHwnd != IntPtr.Zero && Interop.NativeMethods.IsWindow(_ownerHwnd))
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Interop.NativeMethods.SetWindowLongPtr(hwnd, Interop.NativeMethods.GWLP_HWNDPARENT, _ownerHwnd);
        }
    }

    // ---------- layout helpers ----------

    private Border NewCard(string title, out StackPanel body)
    {
        body = new StackPanel();
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, Style = (Style)Resources["Section"] });
        stack.Children.Add(body);
        return new Border { Style = (Style)Resources["CardStyle"], Child = stack };
    }

    private TextBlock FieldLabel(string text, string? tip)
    {
        var tb = new TextBlock { Text = text, Style = (Style)Resources["FieldLabel"] };
        if (tip != null) tb.ToolTip = tip;
        return tb;
    }

    /// <summary>label + textbox stacked, with a shared tooltip and bottom spacing.</summary>
    private FrameworkElement Field(string label, TextBox tb, string? tip = null)
    {
        tb.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (tip != null) tb.ToolTip = tip;
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        sp.Children.Add(FieldLabel(label, tip));
        sp.Children.Add(tb);
        return sp;
    }

    private TextBox FullField(Panel body, string label, string value, string? tip = null)
    {
        var tb = new TextBox { Text = value };
        body.Children.Add(Field(label, tb, tip));
        return tb;
    }

    private static Grid Pair(FrameworkElement a, FrameworkElement? b)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(a, 0);
        g.Children.Add(a);
        if (b != null) { Grid.SetColumn(b, 2); g.Children.Add(b); }
        return g;
    }

    private FrameworkElement LabeledRow(string label, UIElement control, string? tip = null)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        sp.Children.Add(FieldLabel(label, tip));
        sp.Children.Add(control);
        return sp;
    }

    private Button SecondaryButton(string text) => new() { Content = text, Style = (Style)Resources["Secondary"] };

    private Border BuildFooter()
    {
        var previewBtn = SecondaryButton("Preview Full Screen");
        previewBtn.ToolTip = "Save settings and launch the screensaver full-screen now. Move the mouse to exit.";
        previewBtn.Click += OnPreview;

        var saveBtn = new Button { Content = "Save", Style = (Style)Resources["Primary"], IsDefault = true, MinWidth = 96, ToolTip = "Save settings and close." };
        saveBtn.Click += OnSave;
        var cancelBtn = SecondaryButton("Cancel");
        cancelBtn.IsCancel = true;
        cancelBtn.MinWidth = 90;
        cancelBtn.ToolTip = "Discard changes and close.";
        cancelBtn.Click += (_, _) => Close();

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        saveBtn.Margin = new Thickness(0, 0, 10, 0);
        right.Children.Add(saveBtn);
        right.Children.Add(cancelBtn);

        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(previewBtn, 0);
        Grid.SetColumn(right, 1);
        previewBtn.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Children.Add(previewBtn);
        bar.Children.Add(right);

        return new Border
        {
            Background = (Brush)Resources["Card"],
            BorderBrush = (Brush)Resources["Line"],
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 12, 24, 12),
            Child = bar
        };
    }

    private UIElement OrientationRadios(string tip)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, text) in new[] { ("portrait", "Portrait"), ("landscape", "Landscape"), ("both", "Both") })
        {
            var rb = new RadioButton { Content = text, GroupName = "orientation", IsChecked = _config.ImageOrientation == key, ToolTip = tip };
            _orientation[key] = rb;
            panel.Children.Add(rb);
        }
        return panel;
    }

    private UIElement BgColorRadios(string tip)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, text) in new[] { ("black", "Black"), ("grey", "Grey"), ("white", "White"), ("other", "Other") })
        {
            var rb = new RadioButton { Content = text, GroupName = "bg", IsChecked = _config.BgColorType == key, ToolTip = tip };
            rb.Checked += (_, _) => { if (_customHex != null) _customHex.IsEnabled = key == "other"; };
            _bgColor[key] = rb;
            panel.Children.Add(rb);
        }
        return panel;
    }

    private void AddCriterionRow(WeightedCriterion criterion)
    {
        var row = new CriterionRow(criterion, (Style)Resources["Secondary"], r =>
        {
            _criteriaPanel.Children.Remove(r.Container);
            _criteriaRows.Remove(r);
        });
        _criteriaRows.Add(row);
        _criteriaPanel.Children.Add(row.Container);
    }

    // ---------- actions ----------

    private async void OnTestConnection(object sender, RoutedEventArgs e)
    {
        // Disable while in flight: without this, a slow first click's stale result can
        // overwrite a newer one up to 60 seconds later.
        var btn = sender as Button;
        if (btn is not null) btn.IsEnabled = false;
        try
        {
            _testResult.Text = "Testing...";
            var probe = new AppConfig
            {
                StashAddress = AppConfig.NormalizeAddress(_address.Text),
                StashPort = _port.Text.Trim(),
                ApiKey = _apiKey.Text.Trim()
            };
            _testResult.Text = await _testClient.TestConnectionAsync(probe);
        }
        catch (Exception ex)
        {
            _testResult.Text = "Test failed: " + ex.Message;
        }
        finally
        {
            if (btn is not null) btn.IsEnabled = true;
        }
    }

    private void OnPreview(object sender, RoutedEventArgs e)
    {
        OnSave(sender, e, closeAfter: false);
        try
        {
            var exe = Environment.ProcessPath;
            if (exe != null) Process.Start(new ProcessStartInfo(exe, "/s") { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not launch preview: " + ex.Message, "Preview", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSave(object sender, RoutedEventArgs e) => OnSave(sender, e, closeAfter: true);

    private void OnSave(object sender, RoutedEventArgs e, bool closeAfter)
    {
        // Validate weighted rows up front: a row the user typed into must not silently vanish.
        var criteria = new List<WeightedCriterion>();
        for (int i = 0; i < _criteriaRows.Count; i++)
        {
            var row = _criteriaRows[i];
            if (!row.HasContent) continue; // fully empty rows are just dropped
            var c = row.ToCriterion();
            if (c is null)
            {
                MessageBox.Show(this,
                    $"Weighted Pool row {i + 1} is incomplete: the ID must be a positive number and the weight a positive percent.\n\nFix or clear the row, then save again.",
                    "Invalid weighted criterion", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            criteria.Add(c);
        }

        _config.StashAddress = AppConfig.NormalizeAddress(_address.Text);
        _config.StashPort = _port.Text.Trim();
        _config.ApiKey = _apiKey.Text.Trim();
        _config.RetrieveCount = Math.Clamp(ParseInt(_retrieveCount.Text, _config.RetrieveCount), 10, 2000);
        _config.PortraitPercent = Math.Clamp(ParseInt(_portraitPercent.Text, _config.PortraitPercent), 0, 100);
        _config.ScaleVariancePercent = Math.Clamp(ParseInt(_scaleVariance.Text, _config.ScaleVariancePercent), 0, 90);
        _config.TargetCoveragePercent = Math.Clamp(ParseInt(_targetCoverage.Text, _config.TargetCoveragePercent), 10, 95);
        _config.RefreshDelaySeconds = Math.Clamp(ParseInt(_refreshDelay.Text, _config.RefreshDelaySeconds), 2, 3600);
        _config.DelayVariancePercent = Math.Clamp(ParseInt(_delayVariance.Text, _config.DelayVariancePercent), 0, 100);
        _config.MaxMonitors = Math.Clamp(ParseInt(_maxMonitors.Text, _config.MaxMonitors), 1, 4);
        _config.ImageOrientation = SelectedKey(_orientation, "both");
        _config.BgColorType = SelectedKey(_bgColor, "black");
        _config.BgCustomHex = _customHex.Text.Trim();
        _config.IncludedTags = _includedTags.Text.Trim();
        _config.ExcludedTags = _excludedTags.Text.Trim();
        _config.IncludedStudios = _includedStudios.Text.Trim();
        _config.IncludeChildStudios = _includeChildStudios.IsChecked == true;
        _config.DebugOverlay = _debugOverlay.IsChecked == true;
        _config.UseGalleryMetadata = _useGalleryMetadata.IsChecked == true;
        _config.KenBurnsEnabled = _kenBurns.IsChecked == true;
        _config.EnableMarkerVideos = _enableMarkers.IsChecked == true;
        _config.MaxVideosPerMonitor = Math.Clamp(ParseInt(_maxVideos.Text, _config.MaxVideosPerMonitor), 0, 4);
        _config.DiskCacheSizeMB = Math.Clamp(ParseInt(_cacheSize.Text, _config.DiskCacheSizeMB), 256, 65536);

        _config.WeightedCriteria.Clear();
        _config.WeightedCriteria.AddRange(criteria);

        // Reflect normalization back into the UI so the user sees what was actually stored.
        _address.Text = _config.StashAddress;

        var error = ConfigStore.Save(_config);
        if (error is not null)
        {
            MessageBox.Show(this,
                $"Could not save settings:\n{error}\n\nYour changes are still in this window — fix the problem and try again.",
                "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (closeAfter) Close();
    }

    private void RefreshCacheInfo()
    {
        long bytes = ImageService.GetCacheSizeBytes();
        _cacheInfo.Text = $"Current cache: {bytes / (1024 * 1024)} MB in {ImageService.CacheDir}";
    }

    private static string SelectedKey(Dictionary<string, RadioButton> group, string fallback)
    {
        foreach (var kv in group)
            if (kv.Value.IsChecked == true) return kv.Key;
        return fallback;
    }

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text?.Trim(), out var v) ? v : fallback;

    /// <summary>One weighted-criterion editor row.</summary>
    private sealed class CriterionRow
    {
        private readonly ComboBox _type;
        private readonly TextBox _id;
        private readonly TextBox _weight;
        public StackPanel Container { get; }

        public CriterionRow(WeightedCriterion c, Style removeStyle, Action<CriterionRow> onRemove)
        {
            Container = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };

            _type = new ComboBox { Width = 116, Margin = new Thickness(0, 0, 8, 0), ToolTip = "What to weight the pool by: Tag, Performer, or Studio." };
            _type.Items.Add("Tag");
            _type.Items.Add("Performer");
            _type.Items.Add("Studio");
            _type.SelectedIndex = (int)c.Type;

            _id = new TextBox { Width = 92, Margin = new Thickness(0, 0, 8, 0), Text = c.Id > 0 ? c.Id.ToString() : "", ToolTip = "The numeric Stash ID of the tag, performer, or studio." };
            _weight = new TextBox { Width = 72, Margin = new Thickness(0, 0, 8, 0), Text = c.WeightPercent > 0 ? c.WeightPercent.ToString() : "", ToolTip = "Target percent of the pool matching this criterion. Independent of other rows; combined weights may exceed 100%." };

            var remove = new Button { Content = "✕", Style = removeStyle, Width = 34, Height = 30, Padding = new Thickness(0), ToolTip = "Remove this criterion." };
            remove.Click += (_, _) => onRemove(this);

            Container.Children.Add(_type);
            Container.Children.Add(new TextBlock { Text = "ID", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            Container.Children.Add(_id);
            Container.Children.Add(new TextBlock { Text = "%", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            Container.Children.Add(_weight);
            Container.Children.Add(remove);
        }

        /// <summary>True if the user typed anything into the row (distinguishes "left blank" from "invalid").</summary>
        public bool HasContent =>
            !string.IsNullOrWhiteSpace(_id.Text) || !string.IsNullOrWhiteSpace(_weight.Text);

        public WeightedCriterion? ToCriterion()
        {
            if (!int.TryParse(_id.Text?.Trim(), out var id) || id <= 0) return null;
            if (!double.TryParse(_weight.Text?.Trim(), out var weight) || weight <= 0) return null;
            return new WeightedCriterion
            {
                Type = (CriterionType)Math.Max(0, _type.SelectedIndex),
                Id = id,
                WeightPercent = weight
            };
        }
    }
}
