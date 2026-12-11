using System;
using System.Globalization;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Windows.Web.Http;
using YouTube.Uwp.Services;

namespace YouTube.Uwp.Views
{
    // Plays through YouTube's official embedded player and falls back to the mobile site when embedding is refused.
    public sealed partial class VideoPlayerPage : Page
    {
        private const string QueuePrefix = "queue:";
        private const double MinimumResumeSeconds = 5;
        private const double EndThresholdSeconds = 10;

        // Reads the page's own <video> element; returns "error", "none" or "time,duration,ended,paused".
        private const string PollScript =
            "(function(){var e=document.querySelector('.ytp-error');" +
            "if(e&&window.getComputedStyle(e).display!=='none'&&e.offsetHeight>0){return 'error';}" +
            "var v=document.querySelector('video');if(!v){return 'none';}" +
            "return [v.currentTime,v.duration,v.ended?1:0,v.paused?1:0].join(',');})()";

        // Records page-level script errors so a blank player leaves evidence in the diagnostics log.
        private const string ErrorHookScript =
            "(function(){if(window.__utErr){return 'ok';}window.__utErr=[];" +
            "window.addEventListener('error',function(ev){try{window.__utErr.push((ev.message||'resource '+((ev.target&&(ev.target.src||ev.target.href))||'?')).substring(0,120));}catch(x){}},true);" +
            "return 'ok';})()";

        // Short snapshot of what the WebView is actually showing.
        private const string SnapshotScript =
            "(function(){try{var v=document.querySelector('video');var e=document.querySelector('.ytp-error');" +
            "var b=document.body;var s={url:location.href.substring(0,120),title:(document.title||'').substring(0,60),ready:document.readyState," +
            "bodyLen:b?b.innerHTML.length:-1,frames:document.getElementsByTagName('iframe').length," +
            "player:!!document.querySelector('.html5-video-player'),video:!!v};" +
            "if(v){s.vReady=v.readyState;s.vNet=v.networkState;s.vErr=v.error?v.error.code:0;s.src=!!(v.currentSrc||v.src);" +
            "s.t=Math.round(v.currentTime);s.d=v.duration;s.paused=v.paused;}" +
            "if(e){s.ytErr=(e.innerText||'').replace(/\\s+/g,' ').substring(0,120);}" +
            "if(window.__utErr&&window.__utErr.length){s.js=window.__utErr.slice(-3);}" +
            "if(location.hostname.indexOf('youtube.com')>=0){" +
            "var u=window.unhandledErrorMessages?Object.keys(window.unhandledErrorMessages):[];if(u.length){s.ytJs=u.slice(-3).map(function(m){return m.substring(0,150);});}" +
            "s.we=typeof window.writeEmbed;s.boot=window.__utBoot;s.yt=typeof window.yt;s.cfg=!!window.ytcfg;var p=document.getElementById('player');s.pl=p?p.childElementCount:-1;" +
            "var z=function(el){if(!el){return '-';}var r=el.getBoundingClientRect();return Math.round(r.width)+'x'+Math.round(r.height);};" +
            "s.sz='win '+window.innerWidth+'x'+window.innerHeight+' pl '+z(document.getElementById('movie_player'))+' v '+z(v)+' bar '+z(document.querySelector('.ytp-chrome-bottom'))+' prog '+z(document.querySelector('.ytp-progress-bar'));" +
            "var miss=[];var f={IO:window.IntersectionObserver,RO:window.ResizeObserver,CE:window.customElements,QM:window.queueMicrotask," +
            "GT:typeof globalThis!=='undefined'?1:0,AC:window.AbortController,TE:window.TextEncoder,FE:Object.fromEntries,MS:window.MediaSource," +
            "RS:window.ReadableStream,RIC:window.requestIdleCallback,PF:window.Promise&&Promise.prototype['finally'],SD:document.head&&document.head.attachShadow};" +
            "for(var k in f){if(!f[k]){miss.push(k);}}s.missing=miss.join(' ');}" +
            "return JSON.stringify(s);}catch(x){return 'snapshot failed: '+x.message;}})()";

        // Re-runs the embed page's own start-up call to surface the exception that left the player blank.
        private const string ProbeScript =
            "(function(){try{if(typeof window.writeEmbed!=='function'){return 'writeEmbed is '+typeof window.writeEmbed;}" +
            "window.writeEmbed();return 'writeEmbed returned; player='+!!document.querySelector('.html5-video-player');}" +
            "catch(x){return 'writeEmbed threw '+x.name+': '+String(x.message).substring(0,200)+' | '+String(x.stack||'').replace(/\\s+/g,' ').substring(0,400);}})()";

        // Polls without a <video> element before the embed is treated as stalled (blank player).
        private const int StallPollLimit = 4;

        // EdgeHTML lacks APIs YouTube's embed player now assumes, and the embed page calls writeEmbed()
        // before its script has loaded. Add minimal stand-ins, then start the player once it is defined.
        private const string EmbedBootScript =
            "(function(){if(window.__utBoot){return window.__utBoot;}window.__utBoot='waiting';var w=window;" +
            "if(!w.queueMicrotask){w.queueMicrotask=function(cb){Promise.resolve().then(cb)['catch'](function(e){setTimeout(function(){throw e;},0);});};}" +
            "if(!w.requestIdleCallback){w.requestIdleCallback=function(cb){var s=Date.now();return setTimeout(function(){cb({didTimeout:false,timeRemaining:function(){return Math.max(0,50-(Date.now()-s));}});},1);};w.cancelIdleCallback=function(id){clearTimeout(id);};}" +
            "if(!w.TextEncoder){w.TextEncoder=function(){};w.TextEncoder.prototype.encoding='utf-8';" +
            "w.TextEncoder.prototype.encode=function(s){var b=unescape(encodeURIComponent(String(s===undefined?'':s)));var a=new Uint8Array(b.length);for(var i=0;i<b.length;i++){a[i]=b.charCodeAt(i);}return a;};" +
            "w.TextEncoder.prototype.encodeInto=function(s,d){var a=this.encode(s);var n=Math.min(a.length,d.length);d.set(a.subarray(0,n));return{read:String(s).length,written:n};};}" +
            "if(!w.TextDecoder){w.TextDecoder=function(l){this.encoding=l||'utf-8';};w.TextDecoder.prototype.decode=function(v){if(!v){return '';}" +
            "var a=v instanceof Uint8Array?v:new Uint8Array(v.buffer||v,v.byteOffset||0,v.byteLength);var s='';for(var i=0;i<a.length;i+=8192){s+=String.fromCharCode.apply(null,a.subarray(i,i+8192));}" +
            "try{return decodeURIComponent(escape(s));}catch(x){return s;}};}" +
            "if(!w.ResizeObserver){w.ResizeObserver=function(cb){this.cb=cb;this.items=[];this.timer=0;};" +
            "w.ResizeObserver.prototype.observe=function(el){for(var i=0;i<this.items.length;i++){if(this.items[i].el===el){return;}}this.items.push({el:el,w:-1,h:-1});var self=this;" +
            "if(!this.timer){this.timer=setInterval(function(){self.check();},250);}setTimeout(function(){self.check();},0);};" +
            "w.ResizeObserver.prototype.unobserve=function(el){this.items=this.items.filter(function(i){return i.el!==el;});};" +
            "w.ResizeObserver.prototype.disconnect=function(){this.items=[];clearInterval(this.timer);this.timer=0;};" +
            "w.ResizeObserver.prototype.check=function(){var changed=[];for(var i=0;i<this.items.length;i++){var it=this.items[i];var r=it.el.getBoundingClientRect();" +
            "if(r.width!==it.w||r.height!==it.h){it.w=r.width;it.h=r.height;var box={width:r.width,height:r.height,top:0,left:0,right:r.width,bottom:r.height,x:0,y:0};" +
            "changed.push({target:it.el,contentRect:box,contentBoxSize:[{inlineSize:r.width,blockSize:r.height}],borderBoxSize:[{inlineSize:r.width,blockSize:r.height}]});}}" +
            "if(changed.length){try{this.cb(changed,this);}catch(x){setTimeout(function(){throw x;},0);}}};}" +
            "var tries=0;var t=setInterval(function(){tries++;if(document.querySelector('.html5-video-player')){clearInterval(t);window.__utBoot='player already built';return;}" +
            "if(typeof window.writeEmbed==='function'){clearInterval(t);try{window.writeEmbed();window.__utBoot='started';}catch(x){window.__utBoot='start threw '+x.name+': '+String(x.message).substring(0,150);}return;}" +
            "if(tries>100){clearInterval(t);window.__utBoot='writeEmbed never defined';}},100);" +
            "return window.__utBoot;})()";

        // On EdgeHTML the player measures itself too small, leaving a black video and a squeezed control bar
        // in the corner. Pin the player to the frame, ask it to re-measure, and report the sizes it had before.
        private const string LayoutScript =
            "(function(){var d=document;var z=function(el){if(!el){return '-';}var r=el.getBoundingClientRect();return Math.round(r.width)+'x'+Math.round(r.height);};" +
            "var p=d.getElementById('movie_player');var before='win '+window.innerWidth+'x'+window.innerHeight+' pl '+z(p)+' v '+z(d.querySelector('video'))+' bar '+z(d.querySelector('.ytp-chrome-bottom'));" +
            "if(!d.getElementById('__utCss')){var s=d.createElement('style');s.id='__utCss';" +
            "s.textContent='html,body{width:100%;height:100%}#player,#movie_player,.html5-video-player,.html5-video-container{position:absolute!important;top:0!important;left:0!important;width:100%!important;height:100%!important}" +
            "video.html5-main-video{top:0!important;left:0!important;width:100%!important;height:100%!important}.ytp-chrome-bottom{position:absolute!important;top:auto!important;bottom:0!important;left:12px!important;width:calc(100% - 24px)!important}" +
            ".ytp-chrome-controls{width:100%!important}.ytp-left-controls{-ms-flex:1 1 auto!important;flex:1 1 auto!important}.ytp-progress-bar-container{left:0!important;width:100%!important}.player-control-play-pause-icon{display:none!important}';" +
            "(d.head||d.documentElement).appendChild(s);}" +
            "var e;try{e=new Event('resize');}catch(x){e=d.createEvent('UIEvents');e.initUIEvent('resize',true,false,window,0);}window.dispatchEvent(e);" +
            "try{if(p&&p.setSize){p.setSize();}}catch(x){}return before;})()";

        private const string TogglePlayScript =
            "(function(){var v=document.querySelector('video');if(!v){return '';}var p=document.getElementById('movie_player');var play=v.paused;" +
            "try{if(play){if(p&&p.playVideo){p.playVideo();}else{v.play();}}else{if(p&&p.pauseVideo){p.pauseVideo();}else{v.pause();}}}" +
            "catch(x){if(play){v.play();}else{v.pause();}}return play?'playing':'paused';})()";

        private const string SeekScriptStart =
            "(function(s){var v=document.querySelector('video');if(!v){return '';}var p=document.getElementById('movie_player');" +
            "try{if(p&&p.seekTo){p.seekTo(s,true);}else{v.currentTime=s;}}catch(x){v.currentTime=s;}return 'ok';})(";

        // "time,duration,ended,paused,captions,muted" where captions is 1 on, 0 off, -1 unavailable.
        private const string ControlsStateScript =
            "(function(){var v=document.querySelector('video');if(!v){return 'none';}var p=document.getElementById('movie_player');var cc=-1;" +
            "try{if(p){var r=null;try{r=p.getPlayerResponse?p.getPlayerResponse():null;}catch(x){}var c=r&&r.captions&&r.captions.playerCaptionsTracklistRenderer;" +
            "if(!r||(c&&c.captionTracks&&c.captionTracks.length)){var on=false;try{if(p.isSubtitlesOn){on=!!p.isSubtitlesOn();}" +
            "else{var tr=p.getOption('captions','track');on=!!(tr&&tr.languageCode);}}catch(x){}cc=on?1:0;}}}catch(x){}" +
            "return [v.currentTime,v.duration,v.ended?1:0,v.paused?1:0,cc,(p&&p.isMuted?p.isMuted():v.muted)?1:0].join(',');})()";

        private const string ToggleMuteScript =
            "(function(){var v=document.querySelector('video');var p=document.getElementById('movie_player');if(!v){return '';}" +
            "try{if(p.isMuted()){p.unMute();return 'ok';}p.mute();return 'muted';}catch(x){v.muted=!v.muted;return v.muted?'muted':'ok';}})()";

        // Returns "state|details": state is 1 on, 0 off, -1 unavailable; details are logged to diagnose the player API.
        private const string ToggleCaptionsScript =
            "(function(){var p=document.getElementById('movie_player');if(!p){return '-1|no player';}" +
            "var has=function(n){return typeof p[n]==='function';};" +
            "var info='m='+['isSubtitlesOn','toggleSubtitles','toggleSubtitlesOn','loadModule','unloadModule','getOption','setOption','getPlayerResponse'].filter(has).join('+');" +
            "var on=false;try{if(has('isSubtitlesOn')){on=!!p.isSubtitlesOn();}else{var tr=p.getOption('captions','track');on=!!(tr&&tr.languageCode);}}catch(x){}" +
            "var tracks=[];try{tracks=p.getPlayerResponse().captions.playerCaptionsTracklistRenderer.captionTracks||[];}catch(x){}" +
            "info+=' on='+on+' tracks='+tracks.length;" +
            "try{if(on){if(has('unloadModule')){p.unloadModule('captions');}" +
            "if(has('isSubtitlesOn')&&p.isSubtitlesOn()&&has('toggleSubtitles')){p.toggleSubtitles();}return '0|'+info;}" +
            "if(has('toggleSubtitlesOn')){p.toggleSubtitlesOn();}else if(has('toggleSubtitles')){p.toggleSubtitles();}" +
            "if(has('loadModule')){p.loadModule('captions');}" +
            "if(tracks.length&&has('setOption')){var lang=(navigator.language||'en').split('-')[0];var pick=tracks[0];" +
            "for(var i=0;i<tracks.length;i++){if(tracks[i].languageCode&&tracks[i].languageCode.indexOf(lang)===0&&!tracks[i].kind){pick=tracks[i];break;}}" +
            "try{p.setOption('captions','track',{languageCode:pick.languageCode});info+=' set='+pick.languageCode;}catch(x){info+=' setErr='+x.message;}}" +
            "return '1|'+info;}catch(x){return (on?'1':'0')+'|err='+x.message+' '+info;}})()";

        // Reported after a captions toggle: what the player says and whether caption text is in the page.
        private const string CaptionsProbeScript =
            "(function(){var p=document.getElementById('movie_player');var o={};if(!p){return '{}';}" +
            "try{o.isOn=p.isSubtitlesOn?p.isSubtitlesOn():null;}catch(x){o.isOnErr=x.message;}" +
            "try{o.track=p.getOption('captions','track');}catch(x){o.trackErr=x.message;}" +
            "try{var l=p.getOption('captions','tracklist');o.list=l?l.length:null;}catch(x){o.listErr=x.message;}" +
            "o.windows=document.querySelectorAll('.caption-window').length;o.segments=document.querySelectorAll('.ytp-caption-segment').length;" +
            "return JSON.stringify(o);})()";

        // Names the elements in the top-left corner of the player, which YouTube draws even with controls=0.
        private const string CornerProbeScript =
            "(function(){var d=document;var at=function(x,y){var e=d.elementFromPoint(x,y);var a=[];" +
            "while(e&&a.length<4){a.push(e.tagName.toLowerCase()+(e.className&&e.className.baseVal===undefined?'.'+String(e.className).split(' ').join('.'):''));e=e.parentElement;}" +
            "return a.join(' < ');};return '(3,3) '+at(3,3)+' | (40,40) '+at(40,40);})()";

        // JSON describing the current and available playback speeds and qualities.
        private const string PlayerSettingsInfoScript =
            "(function(){var p=document.getElementById('movie_player');var o={};if(!p){return '{}';}" +
            "try{o.rate=p.getPlaybackRate();o.rates=p.getAvailablePlaybackRates();}catch(x){}" +
            "try{o.q=p.getPlaybackQuality();o.qs=p.getAvailableQualityLevels();}catch(x){}return JSON.stringify(o);})()";

        private const string SetRateScriptStart =
            "(function(r){var p=document.getElementById('movie_player');try{p.setPlaybackRate(r);}" +
            "catch(x){var v=document.querySelector('video');if(v){v.playbackRate=r;}}return 'ok';})(";

        private const string SetQualityScriptStart =
            "(function(q){var p=document.getElementById('movie_player');if(!p){return '';}" +
            "try{if(p.setPlaybackQualityRange){p.setPlaybackQualityRange(q,q);}}catch(x){}" +
            "try{if(p.setPlaybackQuality){p.setPlaybackQuality(q);}}catch(x){}return 'ok';})('";

        private const string CaptionsOffSetting = "V2.Player.CaptionsOff";
        private const int CaptionsEnforceTicks = 20;

        private const string ExitElementFullScreenScript =
            "(function(){var d=document;var f=d.exitFullscreen||d.webkitExitFullscreen||d.msExitFullscreen;" +
            "if(f&&(d.fullscreenElement||d.webkitFullscreenElement||d.msFullscreenElement)){f.call(d);}return 'ok';})()";

        private const string MutedGlyph = "\uE74F";
        private const string VolumeGlyph = "\uE767";
        private const string FullScreenGlyphText = "\uE740";
        private const string ExitFullScreenGlyphText = "\uE73F";
        private const string PlayGlyph = "\uE768";
        private const string PauseGlyph = "\uE769";

        private readonly DispatcherTimer pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private readonly DispatcherTimer controlsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private bool updatingSeek;
        private double? pendingSeek;
        private bool controlsBusy;
        private bool videoShown;
        private int ticksSinceShown;
        private bool captionsTouched;
        private bool fullScreen;
        private string chosenQuality;
        private bool systemFullScreen;
        private string videoId;
        private bool queueMode;
        private bool usingFallback;
        private bool advancing;
        private bool libraryAvailable;
        private double lastSavedSeconds = -1;
        private string lastPollKind;
        private int emptyPolls;
        private bool scriptErrorLogged;
        private bool pageActive;

        public VideoPlayerPage()
        {
            InitializeComponent();
            pollTimer.Tick += PollTimer_Tick;
            controlsTimer.Tick += ControlsTimer_Tick;
            PlayerWebView.SizeChanged += async (s, a) =>
            {
                // The user may leave full screen with the system controls (e.g. Shift+Win+Enter).
                if (fullScreen && systemFullScreen && !ApplicationView.GetForCurrentView().IsFullScreenMode) { SetFullScreen(false); }
                if (videoShown && !usingFallback) { await ApplyEmbedLayoutAsync(false); }
            };
            PlayerWebView.NavigationStarting += (s, a) => Log("Navigating " + Describe(a.Uri));
            PlayerWebView.DOMContentLoaded += PlayerWebView_DOMContentLoaded;
            PlayerWebView.UnviewableContentIdentified += (s, a) => Log("Unviewable content " + a.MediaType + " " + Describe(a.Uri));
            PlayerWebView.UnsupportedUriSchemeIdentified += (s, a) => Log("Unsupported URI " + Describe(a.Uri));
        }

        private static void Log(string message)
        {
            DiagnosticLog.Write("V2.Player", message);
        }

        private static string Describe(Uri uri)
        {
            if (uri == null) { return "(none)"; }
            string text = uri.Scheme + "://" + uri.Host + uri.AbsolutePath;
            return text.Length > 100 ? text.Substring(0, 100) : text;
        }

        private async void PlayerWebView_DOMContentLoaded(WebView sender, WebViewDOMContentLoadedEventArgs args)
        {
            try { await sender.InvokeScriptAsync("eval", new[] { ErrorHookScript }); }
            catch (Exception exception) { Log("Error hook failed: " + exception.Message); }

            if (args.Uri != null && args.Uri.Host == "www.youtube.com" && args.Uri.AbsolutePath.StartsWith("/embed/", StringComparison.Ordinal))
            {
                try { Log("Embed boot: " + await sender.InvokeScriptAsync("eval", new[] { EmbedBootScript })); }
                catch (Exception exception) { Log("Embed boot failed: " + exception.Message); }
            }
        }

        private async Task LogSnapshotAsync(string reason)
        {
            string snapshot;
            try { snapshot = await PlayerWebView.InvokeScriptAsync("eval", new[] { SnapshotScript }); }
            catch (Exception exception) { snapshot = "unavailable: " + exception.Message; }
            Log(reason + " " + (usingFallback ? "[mobile site] " : "[embed] ") + snapshot);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            pageActive = true;
            string parameter = e.Parameter as string ?? string.Empty;
            queueMode = parameter.StartsWith(QueuePrefix, StringComparison.Ordinal);
            videoId = queueMode ? parameter.Substring(QueuePrefix.Length) : parameter;
            if (string.IsNullOrWhiteSpace(videoId))
            {
                StatusText.Text = Localizer.Get("Player.VideoIdRequired");
                return;
            }

            NextButton.Visibility = queueMode ? Visibility.Visible : Visibility.Collapsed;
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += Dispatcher_AcceleratorKeyActivated;
            Application.Current.Suspending += App_Suspending;
            try
            {
                await VideoLibrary.Current.LoadAsync();
                libraryAvailable = true;
            }
            catch (Exception exception)
            {
                // Playback still works without the local library; resume and queue progress are skipped.
                DiagnosticLog.WriteException("V2.Player", exception);
            }
            PlayCurrent();
        }

        protected override async void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            pageActive = false;
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -= Dispatcher_AcceleratorKeyActivated;
            SetFullScreen(false);
            Application.Current.Suspending -= App_Suspending;
            pollTimer.Stop();
            controlsTimer.Stop();
            await PollAsync(false);
            // Unload the page so audio stops when leaving the player.
            PlayerWebView.NavigateToString(string.Empty);
        }

        private void PlayCurrent()
        {
            pollTimer.Stop();
            lastSavedSeconds = -1;
            usingFallback = false;
            lastPollKind = null;
            emptyPolls = 0;
            scriptErrorLogged = false;
            pendingSeek = null;
            videoShown = false;
            ticksSinceShown = 0;
            captionsTouched = false;
            chosenQuality = null;
            TransportBar.Visibility = Visibility.Collapsed;
            CaptionsButton.Visibility = Visibility.Collapsed;
            int resume = libraryAvailable ? (int)VideoLibrary.Current.GetResumeSeconds(videoId) : 0;
            StatusText.Text = resume > 0
                ? Localizer.Format("V2.Resuming", FormatTime(resume))
                : Localizer.Get("Player.Loading");

            Uri embed = new Uri("https://www.youtube.com/embed/" + Uri.EscapeDataString(videoId)
                + "?autoplay=1&playsinline=1&rel=0&controls=0&iv_load_policy=3" + (resume > 0 ? "&start=" + resume.ToString(CultureInfo.InvariantCulture) : string.Empty));
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, embed);
            // YouTube requires embedded-player clients to identify themselves; for apps this is https://<app id>.
            request.Headers.Referer = new Uri("https://" + Package.Current.Id.Name.ToLowerInvariant());
            Log("Embed start resume=" + resume.ToString(CultureInfo.InvariantCulture) + " referer=" + request.Headers.Referer.Host
                + " os=" + Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamily);
            PlayerWebView.NavigateWithHttpRequestMessage(request);
            // Poll from the start so a load that never completes is still detected as a stall.
            pollTimer.Start();
            controlsTimer.Start();
        }

        private void PlayFallback(string reason)
        {
            if (usingFallback || !pageActive) { return; }
            Log("Fallback to mobile site: " + reason);
            usingFallback = true;
            lastPollKind = null;
            controlsTimer.Stop();
            TransportBar.Visibility = Visibility.Collapsed;
            int resume = libraryAvailable ? (int)VideoLibrary.Current.GetResumeSeconds(videoId) : 0;
            StatusText.Text = Localizer.Get("V2.PlayerFallback");
            PlayerWebView.Navigate(new Uri("https://m.youtube.com/watch?v=" + Uri.EscapeDataString(videoId)
                + (resume > 0 ? "&t=" + resume.ToString(CultureInfo.InvariantCulture) + "s" : string.Empty)));
        }

        private async void PollTimer_Tick(object sender, object e)
        {
            await PollAsync(true);
        }

        // Returns true when re-running the embed start-up produced a video, so the stall is cleared.
        private async Task<bool> ProbeEmbedAsync()
        {
            pollTimer.Stop();
            string probe;
            try { probe = await PlayerWebView.InvokeScriptAsync("eval", new[] { ProbeScript }); }
            catch (Exception exception) { probe = "probe failed: " + exception.Message; }
            Log("Probe: " + probe);
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (!pageActive || usingFallback) { return true; }
            string result;
            try { result = await PlayerWebView.InvokeScriptAsync("eval", new[] { PollScript }); }
            catch (Exception) { result = "none"; }
            if (result != "none" && result != "error")
            {
                Log("Embed recovered after probe");
                emptyPolls = 0;
                pollTimer.Start();
                return true;
            }
            await LogSnapshotAsync("After probe:");
            return false;
        }

        private async Task PollAsync(bool allowActions)
        {
            if (string.IsNullOrWhiteSpace(videoId)) { return; }
            allowActions = allowActions && pageActive;
            string result;
            try
            {
                result = await PlayerWebView.InvokeScriptAsync("eval", new[] { PollScript });
            }
            catch (Exception exception)
            {
                // The page may still be loading or may block scripts; try again on the next tick.
                if (!scriptErrorLogged)
                {
                    scriptErrorLogged = true;
                    Log("Poll script failed: " + exception.Message);
                }
                return;
            }

            string kind = result == "error" || result == "none" ? result : "video";
            if (kind != lastPollKind)
            {
                lastPollKind = kind;
                await LogSnapshotAsync("State " + kind + ":");
                if (kind == "video" && !usingFallback) { StatusText.Text = string.Empty; }
            }

            if (result == "error")
            {
                if (allowActions && !usingFallback) { PlayFallback("YouTube player error"); }
                return;
            }

            if (result == "none")
            {
                if (allowActions && !usingFallback && ++emptyPolls >= StallPollLimit)
                {
                    await LogSnapshotAsync("Stalled:");
                    if (await ProbeEmbedAsync()) { return; }
                    PlayFallback("no video element after " + (StallPollLimit * pollTimer.Interval.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s");
                }
                return;
            }
            emptyPolls = 0;

            string[] parts = (result ?? string.Empty).Split(',');
            double seconds, duration;
            if (parts.Length != 4
                || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out duration)
                || double.IsNaN(seconds) || double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0)
            {
                return;
            }

            bool ended = parts[2] == "1" || seconds >= duration - EndThresholdSeconds;
            await SavePositionAsync(seconds, ended);
            if (allowActions && parts[2] == "1" && queueMode) { await AdvanceQueueAsync(); }
        }

        private async Task ApplyEmbedLayoutAsync(bool log)
        {
            string before;
            try { before = await PlayerWebView.InvokeScriptAsync("eval", new[] { LayoutScript }); }
            catch (Exception exception) { before = "failed: " + exception.Message; }
            if (!log) { return; }
            Log("Layout fix applied; sizes before: " + before);
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (pageActive && !usingFallback)
            {
                await LogSnapshotAsync("After layout:");
                try { Log("Corner: " + await PlayerWebView.InvokeScriptAsync("eval", new[] { CornerProbeScript })); }
                catch (Exception exception) { Log("Corner probe failed: " + exception.Message); }
            }
        }

        private async void ControlsTimer_Tick(object sender, object e)
        {
            if (controlsBusy) { return; }
            if (!pageActive || usingFallback)
            {
                controlsTimer.Stop();
                return;
            }
            controlsBusy = true;
            try
            {
                if (pendingSeek.HasValue)
                {
                    double target = pendingSeek.Value;
                    pendingSeek = null;
                    await PlayerWebView.InvokeScriptAsync("eval", new[] { SeekScriptStart + target.ToString("0.###", CultureInfo.InvariantCulture) + ")" });
                }

                string[] parts = (await PlayerWebView.InvokeScriptAsync("eval", new[] { ControlsStateScript }) ?? string.Empty).Split(',');
                double seconds, duration;
                if (parts.Length != 6
                    || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
                    || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out duration)
                    || double.IsNaN(seconds) || double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0)
                {
                    return;
                }

                if (!videoShown)
                {
                    videoShown = true;
                    StatusText.Text = string.Empty;
                    TransportBar.Visibility = Visibility.Visible;
                    Task layout = ApplyEmbedLayoutAsync(true);
                }
                ticksSinceShown++;

                UpdateCaptionsButton(parts[4]);
                MuteGlyph.Text = parts[5] == "1" ? MutedGlyph : VolumeGlyph;
                // YouTube may switch captions on by itself shortly after the video starts; honour the user's choice.
                if (parts[4] == "1" && !captionsTouched && ticksSinceShown <= CaptionsEnforceTicks && CaptionsOffPreferred)
                {
                    captionsTouched = true;
                    UpdateCaptionsButton(await ToggleCaptionsAsync());
                    Log("Captions turned off (saved preference)");
                }

                PlayPauseGlyph.Text = parts[3] == "1" ? PlayGlyph : PauseGlyph;
                if (pendingSeek.HasValue) { return; }
                updatingSeek = true;
                SeekSlider.Maximum = Math.Floor(duration);
                SeekSlider.Value = Math.Min(Math.Floor(seconds), SeekSlider.Maximum);
                updatingSeek = false;
                UpdateTimeText(seconds, duration);
            }
            catch (Exception)
            {
                // The page may be navigating; the next tick retries.
            }
            finally
            {
                updatingSeek = false;
                controlsBusy = false;
            }
        }

        private async void MuteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string state = await PlayerWebView.InvokeScriptAsync("eval", new[] { ToggleMuteScript });
                MuteGlyph.Text = state == "muted" ? MutedGlyph : VolumeGlyph;
            }
            catch (Exception exception)
            {
                Log("Mute toggle failed: " + exception.Message);
            }
        }

        // YouTube's own controls are turned off (controls=0), so speed and quality are offered in a native menu.
        private async void PlayerSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            JsonObject info;
            try
            {
                string json = await PlayerWebView.InvokeScriptAsync("eval", new[] { PlayerSettingsInfoScript });
                if (!JsonObject.TryParse(json ?? string.Empty, out info)) { info = new JsonObject(); }
                Log("Settings: " + json);
            }
            catch (Exception exception)
            {
                Log("Settings info failed: " + exception.Message);
                return;
            }

            MenuFlyout flyout = new MenuFlyout();

            JsonArray rates = info.GetNamedArray("rates", null);
            if (rates != null && rates.Count > 1)
            {
                double current = info.GetNamedNumber("rate", 1);
                MenuFlyoutSubItem speed = new MenuFlyoutSubItem { Text = Localizer.Get("V2.PlayerSpeed") };
                foreach (IJsonValue value in rates)
                {
                    if (value.ValueType != JsonValueType.Number) { continue; }
                    double rate = value.GetNumber();
                    ToggleMenuFlyoutItem item = new ToggleMenuFlyoutItem
                    {
                        Text = rate.ToString("0.##", CultureInfo.CurrentCulture) + "×",
                        IsChecked = Math.Abs(rate - current) < 0.001
                    };
                    item.Click += async (s, a) => await RunPlayerScriptAsync(SetRateScriptStart + rate.ToString("0.###", CultureInfo.InvariantCulture) + ")");
                    speed.Items.Add(item);
                }
                flyout.Items.Add(speed);
            }

            JsonArray qualities = info.GetNamedArray("qs", null);
            if (qualities != null && qualities.Count > 1)
            {
                MenuFlyoutSubItem quality = new MenuFlyoutSubItem { Text = Localizer.Get("V2.PlayerQuality") };
                foreach (IJsonValue value in qualities)
                {
                    if (value.ValueType != JsonValueType.String) { continue; }
                    string level = value.GetString();
                    string label = QualityLabel(level);
                    if (label == null) { continue; }
                    ToggleMenuFlyoutItem item = new ToggleMenuFlyoutItem
                    {
                        Text = label,
                        IsChecked = level == (chosenQuality ?? "auto")
                    };
                    item.Click += async (s, a) =>
                    {
                        chosenQuality = level == "auto" ? null : level;
                        await RunPlayerScriptAsync(SetQualityScriptStart + level + "')");
                    };
                    quality.Items.Add(item);
                }
                flyout.Items.Add(quality);
            }

            if (flyout.Items.Count == 0) { return; }
            flyout.ShowAt((FrameworkElement)sender);
        }

        private static string QualityLabel(string level)
        {
            switch (level)
            {
                case "auto": return Localizer.Get("V2.PlayerQualityAuto");
                case "highres": return "4320p";
                case "hd2880": return "2880p";
                case "hd2160": return "2160p";
                case "hd1440": return "1440p";
                case "hd1080": return "1080p";
                case "hd720": return "720p";
                case "large": return "480p";
                case "medium": return "360p";
                case "small": return "240p";
                case "tiny": return "144p";
                default: return null;
            }
        }

        private async Task RunPlayerScriptAsync(string script)
        {
            try { await PlayerWebView.InvokeScriptAsync("eval", new[] { script }); }
            catch (Exception exception) { Log("Player script failed: " + exception.Message); }
        }

        private void FullScreenButton_Click(object sender, RoutedEventArgs e)
        {
            SetFullScreen(!fullScreen);
        }

        // YouTube's own full-screen button only fills the WebView; mirror it with app full screen.
        private void PlayerWebView_ContainsFullScreenElementChanged(WebView sender, object args)
        {
            SetFullScreen(sender.ContainsFullScreenElement);
        }

        private void SetFullScreen(bool on)
        {
            ApplicationView view = ApplicationView.GetForCurrentView();
            if (on && !fullScreen)
            {
                systemFullScreen = view.TryEnterFullScreenMode();
            }
            else if (!on && fullScreen)
            {
                if (view.IsFullScreenMode) { view.ExitFullScreenMode(); }
                systemFullScreen = false;
                if (PlayerWebView.ContainsFullScreenElement)
                {
                    IAsyncOperation<string> exit = PlayerWebView.InvokeScriptAsync("eval", new[] { ExitElementFullScreenScript });
                }
            }
            fullScreen = on;
            Visibility chrome = on ? Visibility.Collapsed : Visibility.Visible;
            HeaderBar.Visibility = chrome;
            AccentBar.Visibility = chrome;
            StatusText.Visibility = chrome;
            FooterBar.Visibility = chrome;
            FullScreenGlyph.Text = on ? ExitFullScreenGlyphText : FullScreenGlyphText;
        }

        private void Dispatcher_AcceleratorKeyActivated(CoreDispatcher sender, AcceleratorKeyEventArgs args)
        {
            if (fullScreen && args.EventType == CoreAcceleratorKeyEventType.KeyDown && args.VirtualKey == VirtualKey.Escape)
            {
                args.Handled = true;
                SetFullScreen(false);
            }
        }

        private static bool CaptionsOffPreferred
        {
            get { return Windows.Storage.ApplicationData.Current.LocalSettings.Values[CaptionsOffSetting] as bool? == true; }
            set { Windows.Storage.ApplicationData.Current.LocalSettings.Values[CaptionsOffSetting] = value; }
        }

        private void UpdateCaptionsButton(string state)
        {
            CaptionsButton.Visibility = state == "1" || state == "0" ? Visibility.Visible : Visibility.Collapsed;
            CaptionsGlyph.Opacity = state == "1" ? 1.0 : 0.4;
        }

        private async void CaptionsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string state = await ToggleCaptionsAsync();
                captionsTouched = true;
                UpdateCaptionsButton(state);
                if (state == "1" || state == "0") { CaptionsOffPreferred = state == "0"; }
                await Task.Delay(TimeSpan.FromSeconds(2));
                if (pageActive && !usingFallback)
                {
                    Log("Captions after toggle: " + await PlayerWebView.InvokeScriptAsync("eval", new[] { CaptionsProbeScript }));
                }
            }
            catch (Exception exception)
            {
                Log("Captions toggle failed: " + exception.Message);
            }
        }

        private async Task<string> ToggleCaptionsAsync()
        {
            string result = await PlayerWebView.InvokeScriptAsync("eval", new[] { ToggleCaptionsScript }) ?? string.Empty;
            int bar = result.IndexOf('|');
            Log("Captions toggle: " + result);
            return bar < 0 ? result : result.Substring(0, bar);
        }

        private void UpdateTimeText(double seconds, double duration)
        {
            TimeText.Text = FormatTime((int)seconds) + " / " + FormatTime((int)duration);
        }

        private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string state = await PlayerWebView.InvokeScriptAsync("eval", new[] { TogglePlayScript });
                if (state == "playing") { PlayPauseGlyph.Text = PauseGlyph; }
                else if (state == "paused") { PlayPauseGlyph.Text = PlayGlyph; }
            }
            catch (Exception exception)
            {
                Log("Play/pause failed: " + exception.Message);
            }
        }

        private void SeekSlider_ValueChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (updatingSeek) { return; }
            pendingSeek = e.NewValue;
            UpdateTimeText(e.NewValue, SeekSlider.Maximum);
        }

        private async Task SavePositionAsync(double seconds, bool ended)
        {
            if (!libraryAvailable) { return; }
            if (!ended && (seconds < MinimumResumeSeconds || Math.Abs(seconds - lastSavedSeconds) < MinimumResumeSeconds)) { return; }
            if (ended && lastSavedSeconds == double.MaxValue) { return; }
            try
            {
                await VideoLibrary.Current.SavePositionAsync(videoId, seconds, ended);
                lastSavedSeconds = ended ? double.MaxValue : seconds;
            }
            catch (Exception exception)
            {
                DiagnosticLog.WriteException("V2.Player", exception);
            }
        }

        private async Task AdvanceQueueAsync()
        {
            if (advancing || !libraryAvailable) { return; }
            advancing = true;
            try
            {
                await UiOperation.RunAsync(StatusText, async () =>
                {
                    await VideoLibrary.Current.RemoveFromQueueAsync(videoId);
                    if (VideoLibrary.Current.QueueIds.Count == 0)
                    {
                        pollTimer.Stop();
                        StatusText.Text = Localizer.Get("V2.QueueFinished");
                        return;
                    }
                    videoId = VideoLibrary.Current.QueueIds[0];
                    PlayCurrent();
                });
            }
            finally { advancing = false; }
        }

        private async void App_Suspending(object sender, SuspendingEventArgs e)
        {
            SuspendingDeferral deferral = e.SuspendingOperation.GetDeferral();
            try { await PollAsync(false); }
            finally { deferral.Complete(); }
        }

        private void PlayerWebView_NavigationCompleted(WebView sender, WebViewNavigationCompletedEventArgs args)
        {
            Log("Navigation " + (args.IsSuccess ? "completed " : "failed status=" + args.WebErrorStatus + " ") + Describe(args.Uri));
            if (!pageActive) { return; }
            if (!args.IsSuccess)
            {
                if (!usingFallback) { PlayFallback("navigation failed " + args.WebErrorStatus); }
                else { StatusText.Text = Localizer.Get("Player.LoadFailed"); }
                return;
            }
            if (StatusText.Text == Localizer.Get("Player.Loading")) { StatusText.Text = string.Empty; }
            pollTimer.Start();
        }

        private void PlayerWebView_NavigationFailed(object sender, WebViewNavigationFailedEventArgs e)
        {
            Log("NavigationFailed status=" + e.WebErrorStatus + " " + Describe(e.Uri));
            if (!pageActive) { return; }
            if (!usingFallback) { PlayFallback("navigation failed " + e.WebErrorStatus); }
            else { StatusText.Text = Localizer.Get("Player.LoadFailed"); }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
            {
                Frame.GoBack();
            }
        }

        private async void NextButton_Click(object sender, RoutedEventArgs e)
        {
            await PollAsync(false);
            await AdvanceQueueAsync();
        }

        private void MobileSiteButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(videoId))
            {
                pollTimer.Stop();
                PlayFallback("user tapped Mobile Site");
            }
        }

        private async void OpenInBrowserButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(videoId))
            {
                await Launcher.LaunchUriAsync(new Uri("https://www.youtube.com/watch?v=" + Uri.EscapeDataString(videoId)));
            }
        }

        private static string FormatTime(int seconds)
        {
            return TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
        }
    }
}
