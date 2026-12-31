using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LAdvancedConnect.Core;
using Microsoft.Win32;

namespace LAdvancedConnect.Pages;

/// <summary>A theme in the gallery.</summary>
public sealed record ThemeTile(ThemeEntry Entry, ThemeFile Theme, BitmapSource Picture);

public partial class UniversalScreenPage : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer brightnessDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly List<ThemeTile> tiles = [];
    /// <summary>The tiles that pass the horizontal or vertical filter.</summary>
    private readonly ObservableCollection<ThemeTile> listed = [];
    private BitmapSource? image;
    private string? clip; // the chosen picture, when it moves
    private ThemeRenderer? renderer;
    private ThemeTile? shown;
    private bool? onlyLandscape;
    private DateTime nextTry;
    private bool live, busy, imageSent, videoSent, movieReady, galleryLoaded;

    private readonly ScreenService service;
    private readonly ScreenOptions options;
    private ScreenModel Model => service.Model;
    public bool IsRound => Model.IsRound;

    public UniversalScreenPage(ScreenService service, ScreenOptions options)
    {
        (this.service, this.options) = (service, options);
        InitializeComponent();
        title.Text = Model.Name;
        if (IsRound)
        {
            (glass.Width, glass.Height, glass.CornerRadius, glass.Padding) = (216, 216, new CornerRadius(108), new Thickness(0));
            picturesArea.Clip = new System.Windows.Media.EllipseGeometry(new Point(105, 105), 105, 105);
            rotate.Content = "Rotate 90°";
            cooler.Visibility = Visibility.Visible;
            timer.Tick += (_, _) => ShowCooler();
            ShowCooler();
        }
        gallery.ItemsSource = listed;
        brightness.Value = options.Brightness;
        brightnessText.Text = $"{brightness.Value:F0}%";
        _ = LoadSavedPictureAsync();
        state.Text = "Close L-Connect 3 and its services before using the screen: only one program can open it at a time.";
        // Keeps running on other pages while the screen is live.
        timer.Tick += async (_, _) => { await ResumeAsync(); if (live || IsVisible) await RefreshAsync(); };
        timer.Start();
        brightnessDelay.Tick += async (_, _) => { brightnessDelay.Stop(); if (live) await TryAsync(() => service.SetBrightnessAsync((int)brightness.Value)); };
        Loaded += async (_, _) => { if (movie.Source is not null) movie.Play(); await RefreshAsync(); };
        Unloaded += (_, _) => movie.Pause();
        service.VideoFailed += message => Dispatcher.BeginInvoke(() => { SetLive(false); state.Text = message; });
        if (App.IsNormalRun && options.Playing is { } last) (last switch { ScreenSource.Clock => clock, ScreenSource.Themes => themes, ScreenSource.Picture => picture, _ => sensors }).IsChecked = true;
    }

    private ScreenSource Source => clock.IsChecked == true ? ScreenSource.Clock : themes.IsChecked == true ? ScreenSource.Themes : picture.IsChecked == true ? ScreenSource.Picture : ScreenSource.Sensors;
    private string? Missing => Source switch
    {
        ScreenSource.Picture when image is null && clip is null => "Choose a picture first.",
        ScreenSource.Themes when gallery.SelectedItem is null && shown is null => "Choose a theme first.",
        _ => null,
    };

    private void Remember(ScreenSource? playing)
    {
        if (options.Playing == playing) return;
        options.Playing = playing;
        Settings.Current.Save();
    }

    /// <summary>Brings back what was on the screen, after a start or after the screen was lost, until the user stops it.</summary>
    private async Task ResumeAsync()
    {
        // The theme or picture may still be loading. Then the next second tries again.
        if (live || !App.IsNormalRun || !apply.IsEnabled || options.Playing != Source || Missing is not null || DateTime.Now < nextTry) return;
        nextTry = DateTime.Now.AddSeconds(15);
        await StartAsync();
    }

    private BitmapSource? Draw() =>
        clock.IsChecked == true ? ScreenArt.Clock(Model, DateTime.Now)
        : picture.IsChecked == true ? (image is null ? null : ScreenArt.Image(Model, image))
        : ScreenArt.Sensors(Model, App.Status.Current, Settings.Current.Temperature);

    private async Task RefreshAsync()
    {
        if (busy) return;
        busy = true;
        try
        {
            if (themes.IsChecked == true) await RefreshThemeAsync();
            else await RefreshPictureAsync();
        }
        finally { busy = false; }
    }

    private async Task RefreshPictureAsync()
    {
        if (picture.IsChecked == true && clip is { } movingPicture)
        {
            preview.Source = null; // the movie is behind it
            if (!live || videoSent) return;
            await TryAsync(async () =>
            {
                var (path, rate) = await PanelVideo.PrepareAsync(Model, movingPicture, null, Model.Width > Model.Height, options.Turn);
                await service.PlayVideoAsync(path, rate);
                videoSent = true;
            });
            return;
        }
        var frame = Draw();
        preview.Source = frame;
        var isPicture = picture.IsChecked == true;
        if (!live || frame is null || (isPicture && imageSent)) return; // a still picture is sent once
        var rotated = options.Turn;
        var jpeg = await Task.Run(() => ScreenArt.ToPanelJpeg(frame, rotated));
        if (await TryAsync(() => service.ShowAsync(jpeg))) (imageSent, videoSent) = (isPicture, false);
    }

    private async Task RefreshThemeAsync()
    {
        if ((gallery.SelectedItem as ThemeTile ?? shown) is not { } tile) { preview.Source = null; return; }
        if (tile != shown)
        {
            renderer?.Dispose();
            renderer = null;
            shown = tile;
            videoSent = false;
            try { renderer = await Task.Run(() => new ThemeRenderer(ThemeFile.Load(tile.Entry.Path))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { shown = null; state.Text = e.Message; return; }
            if (renderer.MissingFonts is { Count: > 0 } missing) state.Text = $"This theme uses fonts that are not installed: {string.Join(", ", missing)}. Arial is used instead.";
            StartMovie(ThemeLibrary.Video(tile.Theme, tile.Entry).Original);
        }
        var (current, reading, fahrenheit, rotated) = (renderer!, App.Status.Current, Settings.Current.Fahrenheit, options.Turn);
        var (overMovie, send) = (movieReady, live);
        var (seen, png, jpeg) = await Task.Run(() =>
        {
            using var bitmap = current.Render(reading, DateTime.Now, fahrenheit, overMovie);
            var source = ThemeRenderer.ToSource(bitmap);
            if (!send) return (source, null, null);
            if (!tile.Theme.HasVideo) return (source, (byte[]?)null, ScreenArt.ToPanelJpeg(source, rotated));
            if (overMovie) return (source, ThemeRenderer.ToPanelPng(bitmap, rotated), null);
            using var layer = current.Render(reading, DateTime.Now, fahrenheit, true, false);
            return (source, ThemeRenderer.ToPanelPng(layer, rotated), (byte[]?)null);
        });
        preview.Source = seen;
        if (!live) return;
        if (jpeg is not null) { if (await TryAsync(() => service.ShowAsync(jpeg))) videoSent = false; }
        else if (png is not null)
            await TryAsync(async () =>
            {
                if (!videoSent)
                {
                    var (original, raw) = ThemeLibrary.Video(tile.Theme, tile.Entry);
                    var before = state.Text;
                    state.Text = "Preparing the video…";
                    var (path, rate) = await PanelVideo.PrepareAsync(Model, original, raw, tile.Theme.IsLandscape, rotated);
                    await service.PlayVideoAsync(path, rate);
                    videoSent = true;
                    state.Text = before;
                }
                await service.ShowOverlayAsync(png);
            });
    }

    private void StartMovie(string? path)
    {
        movieReady = false;
        movie.Close();
        movie.Source = path is null ? null : new Uri(path);
        if (path is not null && IsLoaded) movie.Play();
    }

    private void MovieOpened(object sender, RoutedEventArgs e) => movieReady = themes.IsChecked == true || picture.IsChecked == true;
    private void MovieEnded(object sender, RoutedEventArgs e) { movie.Position = TimeSpan.Zero; movie.Play(); }
    private void MovieFailed(object? sender, ExceptionRoutedEventArgs e) => movieReady = false; // the still frame stays

    private async Task LoadGalleryAsync()
    {
        if (galleryLoaded) return;
        galleryLoaded = true;
        var damaged = 0;
        foreach (var entry in ThemeLibrary.List(Model))
            if (!await AddTileAsync(entry)) damaged++;
        if (tiles.Count == 0) state.Text = "No themes yet. Import a ZIP exported by L-Connect 3.";
        else if (damaged > 0) state.Text = $"{damaged} themes could not be opened.";
    }

    private async Task<bool> AddTileAsync(ThemeEntry entry, bool first = false)
    {
        try
        {
            var reading = App.Status.Current;
            var tile = await Task.Run(() =>
            {
                var theme = ThemeFile.Load(entry.Path);
                if (!Model.Accepts(theme)) throw new IOException("Theme for another screen.");
                using var drawing = new ThemeRenderer(theme);
                using var bitmap = drawing.Render(reading, DateTime.Now, Settings.Current.Fahrenheit, false);
                using var small = new System.Drawing.Bitmap(bitmap, bitmap.Width / (IsRound ? 3 : 4), bitmap.Height / (IsRound ? 3 : 4));
                return new ThemeTile(entry, theme with { Name = theme.Name.Replace("离线改推流", "LCD-C "), Background = null, Elements = [] }, ThemeRenderer.ToSource(small)); // the pictures are read again when chosen
            });
            tiles.Insert(first ? 0 : tiles.Count, tile);
            if (Passes(tile)) listed.Insert(first ? 0 : listed.Count, tile);
            if (first || (gallery.SelectedItem is null && IsSaved(entry))) gallery.SelectedItem = tile;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A theme of L-Connect is still the chosen one when only its copy remains.</summary>
    private bool IsSaved(ThemeEntry entry) => entry.Path == options.Theme
        || (!entry.Imported && !File.Exists(options.Theme) && Path.GetFileName(entry.Path) == Path.GetFileName(options.Theme));

    private bool Passes(ThemeTile tile) => onlyLandscape is not { } wanted || tile.Theme.IsLandscape == wanted;

    /// <summary>Hiding the theme in use must not stop it: it stays on the screen until another one is chosen.</summary>
    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        // The button left behind may still count as checked here, so the choice comes from the one clicked.
        onlyLandscape = sender == filterLandscape ? true : sender == filterPortrait ? false : null;
        if (!IsLoaded) return;
        listed.Clear();
        foreach (var tile in tiles.Where(Passes)) listed.Add(tile);
        if (shown is not null && listed.Contains(shown)) gallery.SelectedItem = shown;
    }

    private async void ThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        remove.Visibility = gallery.SelectedItem is ThemeTile { Entry.Imported: true } ? Visibility.Visible : Visibility.Collapsed;
        if (gallery.SelectedItem is not ThemeTile tile) return;
        options.Theme = tile.Entry.Path;
        Settings.Current.Save();
        await RefreshAsync();
    }

    private async void ImportClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "L-Connect theme|*.zip" };
        if (dialog.ShowDialog() != true) return;
        themes.IsChecked = true;
        state.Text = "Importing…";
        try
        {
            var entry = await Task.Run(() => ThemeLibrary.Import(Model, dialog.FileName));
            filterAll.IsChecked = true;
            await LoadGalleryAsync();
            if (tiles.FirstOrDefault(t => t.Entry == entry) is { } known) gallery.SelectedItem = known;
            else await AddTileAsync(entry, true);
            state.Text = "Theme imported.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { state.Text = error.Message; }
    }

    private async void RemoveClicked(object sender, RoutedEventArgs e)
    {
        if (gallery.SelectedItem is not ThemeTile { Entry.Imported: true } tile) return;
        if (MessageBox.Show($"Delete the theme \"{tile.Theme.Name}\" from this program?", "Delete theme", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Remember(null);
        if (live) { SetLive(false); await service.DisconnectAsync(); }
        StartMovie(null);
        shown = null;
        tiles.Remove(tile);
        listed.Remove(tile);
        try { ThemeLibrary.Remove(tile.Entry); state.Text = "Theme deleted."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { state.Text = error.Message; }
    }

    private async Task<bool> TryAsync(Func<Task> action)
    {
        try { await action(); return true; }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
            SetLive(false);
            state.Text = e.Message;
            await service.DisconnectAsync();
            return false;
        }
    }

    private void SetLive(bool value)
    {
        live = value;
        imageSent = videoSent = false;
        apply.IsEnabled = !value;
        release.IsEnabled = value;
    }

    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (Missing is { } missing) { state.Text = missing; return; }
        await StartAsync();
    }

    private async Task StartAsync()
    {
        apply.IsEnabled = false;
        if (!await TryAsync(() => service.SetBrightnessAsync((int)brightness.Value))) return;
        SetLive(true);
        Remember(Source);
        state.Text = $"Connected. Firmware {service.Firmware}.";
        await RefreshAsync();
    }

    private async void StopClicked(object sender, RoutedEventArgs e)
    {
        Remember(null);
        SetLive(false);
        await service.DisconnectAsync();
        state.Text = "Screen released. You can open L-Connect 3 again.";
    }

    private async void SourceChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        if (live) Remember(Source);
        imageSent = videoSent = false;
        var isTheme = themes.IsChecked == true;
        gallery.Visibility = themeTools.Visibility = isTheme ? Visibility.Visible : Visibility.Collapsed;
        pictureTools.Visibility = picture.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        contentCard.VerticalAlignment = isTheme ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        filters.Visibility = isTheme && !IsRound ? Visibility.Visible : Visibility.Collapsed;
        if (isTheme) { if (shown is not null) StartMovie(ThemeLibrary.Video(shown.Theme, shown.Entry).Original); _ = LoadGalleryAsync(); }
        else StartMovie(picture.IsChecked == true ? clip : null);
        await RefreshAsync();
    }

    private async void ChooseClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Pictures, GIFs and videos|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi" };
        if (dialog.ShowDialog() != true) return;
        if (!await LoadPictureAsync(dialog.FileName)) return;
        options.Image = dialog.FileName;
        Settings.Current.Save();
        imageSent = videoSent = false;
        if (picture.IsChecked == true) StartMovie(clip);
        picture.IsChecked = true;
        await RefreshAsync();
    }

    /// <summary>The page may already show the picture source when the saved GIF is ready, so its preview starts here.</summary>
    private async Task LoadSavedPictureAsync()
    {
        if (await LoadPictureAsync(options.Image) && picture.IsChecked == true) StartMovie(clip);
    }

    private async Task<bool> LoadPictureAsync(string? path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            if (!await Task.Run(() => PanelVideo.IsAnimated(path)))
            {
                if (!LoadImage(path)) throw new IOException("That picture could not be opened.");
                clip = null;
                return true;
            }
            var before = state.Text;
            state.Text = "Preparing the animation…";
            clip = await PanelVideo.ImportAsync(Model, path);
            image = null;
            state.Text = before;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { state.Text = e.Message; return false; }
    }

    private bool LoadImage(string? path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path);
            bitmap.EndInit();
            bitmap.Freeze();
            image = bitmap;
            return true;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    private void BrightnessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        brightnessText.Text = $"{e.NewValue:F0}%";
        options.Brightness = (int)e.NewValue;
        Settings.Current.Save();
        brightnessDelay.Stop();
        brightnessDelay.Start();
    }

    private async void RotateClicked(object sender, RoutedEventArgs e)
    {
        options.Turn = (options.Turn + (IsRound ? 90 : 180)) % 360;
        Settings.Current.Save();
        imageSent = videoSent = false;
        await RefreshAsync();
    }

    private void ShowCooler()
    {
        var r = App.Status.Current;
        static string Rpm(double? value) => value is { } v ? $"{v:F0} RPM" : "—";
        (pump.Text, coolerFans.Text) = (Rpm(r.Pump), Rpm(r.CpuFan));
    }

    /// <summary>Shows a picture or GIF without keeping it, for "--shot".</summary>
    public async Task ShowPictureAsync(string path)
    {
        await LoadPictureAsync(path);
        picture.IsChecked = true;
        await Task.Delay(1500);
    }

    /// <summary>Shows the gallery with one theme, for "--shot".</summary>
    public async Task ShowThemesAsync(bool landscape)
    {
        themes.IsChecked = true;
        for (var i = 0; i < 40 && tiles.Count < (IsRound ? 10 : 25); i++) await Task.Delay(100);
        if (!IsRound) (landscape ? filterLandscape : filterPortrait).IsChecked = true;
        gallery.SelectedIndex = 0;
        await Task.Delay(2500);
    }
}
