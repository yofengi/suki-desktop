using System;
using System.ComponentModel;
using System.Collections.Generic;
using Microsoft.Web.WebView2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;

namespace Hearthroom {
    public sealed partial class BrowserTab : TabEntry {
        public string Initial => Label.Length == 0 ? "绮" : System.Globalization.StringInfo.GetNextTextElement(Label);
        public ImageSource Icon { get; private set; }
        public Visibility Dot => Unread ? Visibility.Visible : Visibility.Collapsed;
        public int SpeakerColumn => Detail == Visibility.Visible ? 1 : 0;
        public int SpeakerRow => Detail == Visibility.Visible ? 0 : 1;
        internal override void Compact(bool value) {
            base.Compact(value);
            Changed(nameof(SpeakerColumn)); Changed(nameof(SpeakerRow));
        }
        bool playing, muted;
        public Visibility SpeakerVisibility => playing || muted ? Visibility.Visible : Visibility.Collapsed;
        public string SpeakerGlyph => muted ? "\uE74F" : "\uE767";
        public string MuteAction => muted ? "取消静音" : "静音标签页";
        internal void ReadAudio(CoreWebView2 core, object args) {
            if (Closed) return;
            playing = core.IsDocumentPlayingAudio;
            muted = core.IsMuted;
            Changed(nameof(SpeakerVisibility)); Changed(nameof(SpeakerGlyph)); Changed(nameof(MuteAction));
        }
        internal void ToggleMute() {
            SetMuted(!(Core?.IsMuted ?? muted));
        }
        internal void Reload() {
            if (Closed || Core == null) return;
            Core.Resume();
            HiddenSince = DateTime.UtcNow;
            Core.Reload();
        }
        internal SitePalette Palette;
        internal string ThemeMessage;
        internal Shell Owner;
        public bool Busy { get; private set; }
        public bool Unread { get; private set; }
        internal CoreWebView2Controller View;
        internal CoreWebView2 Core;
        internal readonly HashSet<CoreWebView2Frame> Frames = new();
        internal System.Windows.Forms.NotifyIcon Notification;
        internal Uri Address;
        internal string Card, CardTitle;
        internal DateTime HiddenSince;
        internal bool Closed, Failed, Dormant, SuspendAfterLoad;
        internal System.Threading.Tasks.Task Suspension;
        internal bool Muted => muted;
        internal void SetMuted(bool value) {
            if (Closed) return;
            if (Core != null) Core.IsMuted = value;
            muted = value;
            Changed(nameof(SpeakerVisibility)); Changed(nameof(SpeakerGlyph)); Changed(nameof(MuteAction));
        }
        internal bool HasStage, HasDraft;
        internal void SetIcon(ImageSource image) { Icon = image; Changed(nameof(Icon)); }
        internal void Status(bool busy, bool unread) {
            Busy = busy; Unread = unread; Changed(nameof(Busy)); Changed(nameof(Dot));
        }

    }
}
