#if IOS
using System.Diagnostics.CodeAnalysis;
using AVFoundation;
using CoreAnimation;
using CoreFoundation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Handlers;
using MuscleCuties.UI.Controls.Exercise;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Services.Exercise;
using UIKit;

namespace MuscleCuties.UI.Platforms.iOS.Handlers;

/// <summary>Maps one <see cref="ExerciseLoopView"/> to its native loop host.</summary>
public sealed class ExerciseLoopViewHandler : ViewHandler<ExerciseLoopView, ExerciseLoopHostView>
{
    public static readonly IPropertyMapper<ExerciseLoopView, ExerciseLoopViewHandler> LoopMapper =
        new PropertyMapper<ExerciseLoopView, ExerciseLoopViewHandler>(ViewMapper)
        {
            [nameof(ExerciseLoopView.LoopFile)] = MapSource,
            [nameof(ExerciseLoopView.PosterFile)] = MapSource,
            [nameof(ExerciseLoopView.NextLoopFile)] = MapNext,
            [nameof(ExerciseLoopView.IsRequested)] = MapRequested,
        };

    public ExerciseLoopViewHandler() : base(LoopMapper)
    {
    }

    protected override ExerciseLoopHostView CreatePlatformView() => new();

    protected override void ConnectHandler(ExerciseLoopHostView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.SetSource(VirtualView.LoopFile, VirtualView.PosterFile);
        platformView.SetRequested(VirtualView.IsRequested);
        platformView.SetNext(VirtualView.NextLoopFile);
        ExerciseLoopPlayback.Register(platformView);
    }

    protected override void DisconnectHandler(ExerciseLoopHostView platformView)
    {
        ExerciseLoopPlayback.Unregister(platformView);
        platformView.Detach();
        base.DisconnectHandler(platformView);
    }

    private static void MapSource(ExerciseLoopViewHandler handler, ExerciseLoopView view) =>
        handler.PlatformView?.SetSource(view.LoopFile, view.PosterFile);

    private static void MapNext(ExerciseLoopViewHandler handler, ExerciseLoopView view) =>
        handler.PlatformView?.SetNext(view.NextLoopFile);

    private static void MapRequested(ExerciseLoopViewHandler handler, ExerciseLoopView view) =>
        handler.PlatformView?.SetRequested(view.IsRequested);
}

/// <summary>Native view: one AVPlayerLayer with the poster above it until the layer has a frame to show. The loop
/// is played by AVPlayerLooper, so it restarts without a hitch. Muted, no audio session use.</summary>
[SuppressMessage("Design", "CA1010:Collections should implement generic interface",
    Justification = "UIKit view type; the collection protocol comes from NSObject.")]
public sealed class ExerciseLoopHostView : UIView
{
    private const int FilePixels = 720;

    private readonly UIImageView _poster = new()
    {
        ContentMode = UIViewContentMode.ScaleAspectFit,
        UserInteractionEnabled = false,
        BackgroundColor = UIColor.Clear,
        ClipsToBounds = true,
    };

    private AVQueuePlayer? _player;
    private AVPlayerLooper? _looper;
    private AVPlayerLayer? _playerLayer;
    private IDisposable? _readyObserver;
    private string _loopFile = string.Empty;
    private string _posterFile = string.Empty;
    private string _nextLoopFile = string.Empty;
    private int _posterPixels;
    private bool _requested = true;
    private bool _isPlaying;
    private bool _hasFrame;
    private bool _failed;

    public ExerciseLoopHostView()
    {
        BackgroundColor = UIColor.Clear;
        UserInteractionEnabled = false;
        IsAccessibilityElement = false;
        AccessibilityElementsHidden = true;
        ClipsToBounds = true;
        AddSubview(_poster);
        _poster.Hidden = true;
    }

    internal bool IsPlaying => _isPlaying;

    internal string LoopFile => _loopFile;

    public void SetSource(string? loopFile, string? posterFile)
    {
        loopFile ??= string.Empty;
        posterFile ??= string.Empty;
        if (string.Equals(_loopFile, loopFile, StringComparison.Ordinal) &&
            string.Equals(_posterFile, posterFile, StringComparison.Ordinal))
            return;

        _loopFile = loopFile;
        _posterFile = posterFile;
        _poster.Image = null;
        _posterPixels = 0;
        LoadPlayer();
        LoadPoster();
        ExerciseLoopPlayback.Reconcile();
    }

    /// <summary>Opens the video and reads the poster of the loop likely to be shown next.</summary>
    public void SetNext(string? loopFile)
    {
        _nextLoopFile = loopFile ?? string.Empty;
        LoadNext();
    }

    public void SetRequested(bool requested)
    {
        if (_requested == requested) return;
        _requested = requested;
        ExerciseLoopPlayback.Reconcile();
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _poster.Frame = Bounds;
        _playerLayer?.Frame = Bounds;
        CATransaction.Commit();
        LoadPoster();
        LoadNext();
    }

    internal bool IsEligible()
    {
        if (!_requested || _failed || _player is null) return false;
        if (MotionSettings.ReduceMotion) return false;
        if (UIApplication.SharedApplication.ApplicationState != UIApplicationState.Active) return false;
        if (_looper?.Status == AVPlayerLooperStatus.Failed) return false;
        if (_player.CurrentItem is { Status: AVPlayerItemStatus.Failed }) return false;
        if (Window is null) return false;

        for (var ancestor = (UIView?)this; ancestor is not null; ancestor = ancestor.Superview)
        {
            if (ancestor.Hidden || ancestor.Alpha < 0.01f) return false;
        }

        var visible = ConvertRectToView(Bounds, null);
        var windowBounds = Window.Bounds;
        visible = CGRect.Intersect(visible, windowBounds);
        if (visible.Width < 4 || visible.Height < 4) return false;

        for (var ancestor = Superview; ancestor is not null && ancestor != Window; ancestor = ancestor.Superview)
        {
            var clip = ancestor.ConvertRectToView(ancestor.Bounds, null);
            visible = CGRect.Intersect(visible, clip);
            if (visible.Width < 4 || visible.Height < 4) return false;
        }

        return true;
    }

    internal void PlayForPolicy()
    {
        if (_isPlaying || _player is null) return;
        _player.Play();
        _isPlaying = true;
        ShowPoster();
        ExerciseLoopLog("play");
    }

    internal void PauseForPolicy()
    {
        if (!_isPlaying && _player is not { Rate: > 0 }) return;
        _player?.Pause();
        _isPlaying = false;
        ShowPoster();
        ExerciseLoopLog("pause");
    }

    public void Detach()
    {
        _readyObserver?.Dispose();
        _readyObserver = null;
        _looper?.DisableLooping();
        _looper?.Dispose();
        _looper = null;
        _player?.Pause();
        _player?.RemoveAllItems();
        _playerLayer?.RemoveFromSuperLayer();
        _playerLayer?.Dispose();
        _playerLayer = null;
        _player?.Dispose();
        _player = null;
        _isPlaying = false;
        _hasFrame = false;
    }

    // The poster gives way only to a playing layer that has a frame, so there is never a blank between them.
    private void ShowPoster() => _poster.Hidden = _poster.Image is null || (_isPlaying && _hasFrame);

    private void OnReadyForDisplay()
    {
        if (_playerLayer is not { ReadyForDisplay: true }) return;
        _hasFrame = true;
        ShowPoster();
    }

    private int ShownPixels() =>
        (int)Math.Min(FilePixels, Math.Ceiling(Math.Max(Bounds.Width, Bounds.Height) * UIScreen.MainScreen.Scale));

    private void LoadPoster()
    {
        var pixels = ShownPixels();
        if (pixels <= 0 || _posterFile.Length == 0 || pixels == _posterPixels)
        {
            ShowPoster();
            return;
        }

        _posterPixels = pixels;
        _ = LoadPosterAsync(_posterFile, pixels);
    }

    private async Task LoadPosterAsync(string file, int pixels)
    {
        var image = await ExercisePosters.LoadAsync(file, pixels);
        if (_posterFile != file || _posterPixels != pixels) return;
        _poster.Image = image;
        ShowPoster();
    }

    private void LoadNext()
    {
        if (_nextLoopFile.Length == 0 || _nextLoopFile == _loopFile) return;
        ExerciseLoopAssets.For(_nextLoopFile);
        var pixels = ShownPixels();
        if (pixels > 0 && ExerciseArtFiles.PosterFileFor(_nextLoopFile) is { } poster)
            _ = ExercisePosters.LoadAsync(poster, pixels);
    }

    private void LoadPlayer()
    {
        Detach();
        _failed = false;
        if (_loopFile.Length == 0)
        {
            _failed = true;
            return;
        }

        try
        {
            if (ExerciseLoopAssets.For(_loopFile) is not { } asset)
            {
                _failed = true;
                ExerciseLoopLog("load failed (missing); poster shown");
                return;
            }

            using var template = new AVPlayerItem(asset);
            _player = new AVQueuePlayer { Muted = true };
            _looper = AVPlayerLooper.FromPlayer(_player, template);
            _playerLayer = AVPlayerLayer.FromPlayer(_player);
            _playerLayer.VideoGravity = AVLayerVideoGravity.ResizeAspect;
            _playerLayer.Frame = Bounds;
            Layer.InsertSublayer(_playerLayer, 0);
            _readyObserver = _playerLayer.AddObserver("readyForDisplay", NSKeyValueObservingOptions.New,
                _ => DispatchQueue.MainQueue.DispatchAsync(OnReadyForDisplay));
        }
        catch (Exception exception)
        {
            _failed = true;
            ExerciseLoopLog($"load failed: {exception.GetType().Name}; poster shown");
        }
    }

    private void ExerciseLoopLog(string state)
    {
#if DEBUG
        Console.WriteLine($"[ExerciseLoop] {state} {_loopFile}");
#endif
    }
}

/// <summary>The opened videos of the most recent loops, so the next exercise starts without waiting for its file.</summary>
internal static class ExerciseLoopAssets
{
    private const int Limit = 3;
    private static readonly string[] Keys = ["playable", "duration", "tracks"];
    private static readonly List<(string File, AVUrlAsset Asset)> Recent = new();

    public static AVUrlAsset? For(string file)
    {
        var index = Recent.FindIndex(entry => entry.File == file);
        if (index >= 0)
        {
            var found = Recent[index];
            Recent.RemoveAt(index);
            Recent.Add(found);
            return found.Asset;
        }

        if (ExercisePosters.PathFor(file) is not { } path) return null;
        var asset = new AVUrlAsset(NSUrl.FromFilename(path));
        asset.LoadValuesAsynchronously(Keys, static () => { });
        // A dropped asset may still be playing; the collector releases it once no player holds it.
        if (Recent.Count >= Limit) Recent.RemoveAt(0);
        Recent.Add((file, asset));
        return asset;
    }
}

/// <summary>
/// Owns the single playing loop. One shared quarter-second timer chooses the first registered host that
/// is requested, ready, visible in the window and not clipped by a scroll view or ancestor; every other
/// host pauses and shows its poster. Motion, background and reduce-motion checks run on each tick and on
/// app lifecycle notifications, so no loop keeps playing off screen or behind the app switcher.
/// </summary>
internal static class ExerciseLoopPlayback
{
    private static readonly List<WeakReference<ExerciseLoopHostView>> Hosts = new();
    private static NSTimer? _timer;
    private static NSObject? _backgroundObserver;
    private static NSObject? _resignObserver;
    private static NSObject? _activeObserver;
    private static bool _reconciling;

    internal static void Register(ExerciseLoopHostView host)
    {
        Prune();
        Hosts.Add(new WeakReference<ExerciseLoopHostView>(host));
        EnsureTimer();
        Reconcile();
    }

    internal static void Unregister(ExerciseLoopHostView host)
    {
        Hosts.RemoveAll(reference => !reference.TryGetTarget(out var target) || ReferenceEquals(target, host));
        host.PauseForPolicy();
        if (LiveHosts().Count == 0) StopTimer();
    }

    internal static void Reconcile()
    {
        if (_reconciling) return;
        _reconciling = true;
        try
        {
            var live = LiveHosts();
            if (live.Count == 0)
            {
                StopTimer();
                return;
            }

            var chosen = live.FirstOrDefault(host => host.IsPlaying && host.IsEligible())
                         ?? live.FirstOrDefault(host => host.IsEligible());
            foreach (var host in live)
            {
                if (ReferenceEquals(host, chosen)) host.PlayForPolicy();
                else host.PauseForPolicy();
            }
        }
        finally
        {
            _reconciling = false;
        }
    }

    private static List<ExerciseLoopHostView> LiveHosts()
    {
        var live = new List<ExerciseLoopHostView>();
        for (var index = Hosts.Count - 1; index >= 0; index--)
        {
            if (Hosts[index].TryGetTarget(out var host)) live.Add(host);
            else Hosts.RemoveAt(index);
        }
        live.Reverse();
        return live;
    }

    private static void Prune() => Hosts.RemoveAll(reference => !reference.TryGetTarget(out _));

    private static void EnsureTimer()
    {
        if (_timer is not null) return;
        _timer = NSTimer.CreateRepeatingTimer(TimeSpan.FromMilliseconds(250), _ => Reconcile());
        NSRunLoop.Main.AddTimer(_timer, NSRunLoopMode.Common);
        var center = NSNotificationCenter.DefaultCenter;
        _backgroundObserver ??= center.AddObserver(UIApplication.DidEnterBackgroundNotification, _ => PauseAll());
        _resignObserver ??= center.AddObserver(UIApplication.WillResignActiveNotification, _ => PauseAll());
        _activeObserver ??= center.AddObserver(UIApplication.DidBecomeActiveNotification, _ => Reconcile());
    }

    private static void StopTimer()
    {
        if (_timer is null) return;
        _timer.Invalidate();
        _timer.Dispose();
        _timer = null;
        var center = NSNotificationCenter.DefaultCenter;
        if (_backgroundObserver is not null) center.RemoveObserver(_backgroundObserver);
        if (_resignObserver is not null) center.RemoveObserver(_resignObserver);
        if (_activeObserver is not null) center.RemoveObserver(_activeObserver);
        _backgroundObserver = null;
        _resignObserver = null;
        _activeObserver = null;
    }

    private static void PauseAll()
    {
        foreach (var host in LiveHosts()) host.PauseForPolicy();
    }
}
#endif
