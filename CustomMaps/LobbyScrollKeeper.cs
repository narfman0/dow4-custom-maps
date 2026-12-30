using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using KingArt.Ui.Public.MVVM;
using UnityEngine;
using UnityEngine.UI;

namespace DoW4CustomMaps
{
    /// <summary>
    /// Keeps the lobby list at the position chosen by the player. When a slot menu opens or the lobby refreshes, the
    /// game's layout pass sends the list to the top, after LateUpdate and before the canvas is drawn. So only actual
    /// scroll input may change the position, and every other move is undone right before drawing, where it is not seen.
    /// </summary>
    public sealed class LobbyScrollKeeper : MonoBehaviour
    {
        /// <summary>The one component created by the plugin, or null when the option is off.</summary>
        internal static LobbyScrollKeeper Instance;

        readonly List<Entry> _entries = new List<Entry>();
        Action _renderAction;
        Canvas.WillRenderCanvases _renderHandler;
        IntPtr _rowsPointer;
        int _lastRefreshFrame;
        int _scansLeft;
        float _nextScan;
        int _playerFrame = -2;
        bool _inputSeen;
        bool _renderSubscribed;

        public LobbyScrollKeeper(System.IntPtr ptr) : base(ptr)
        {
        }

        /// <summary>A binding and one of its ScrollRects, plus the state needed to check that ScrollRect.</summary>
        sealed class Entry
        {
            internal ListBinding Binding;
            internal ScrollRect ScrollRect;
            internal RectTransform Content;
            internal ScrollMemory Memory = new ScrollMemory();
            internal int InactiveFrames;
        }

        /// <summary>
        /// Starts or stops tracking for one lobby refresh. The rows pointer identifies the list, since wrapper
        /// objects for the same IL2CPP list do not necessarily compare equal.
        /// </summary>
        internal static void OnRefresh(IntPtr rowsPointer, bool wanted)
        {
            try
            {
                var keeper = Instance;
                if (keeper == null)
                {
                    return;
                }

                if (!wanted)
                {
                    keeper.ReleaseAll();
                    keeper.enabled = false;
                    return;
                }

                if (rowsPointer != keeper._rowsPointer)
                {
                    keeper.ReleaseAll();
                    keeper._rowsPointer = rowsPointer;
                }

                keeper._lastRefreshFrame = Time.frameCount;
                if (keeper._entries.Count == 0)
                {
                    keeper._scansLeft = 3;
                }

                keeper.enabled = true;
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
            }
        }

        /// <summary>Records actual player input without ever letting input tracking break the game.</summary>
        internal static void PlayerScrolled()
        {
            try
            {
                var keeper = Instance;
                if (keeper != null)
                {
                    keeper._playerFrame = Time.frameCount;
                    keeper._inputSeen = true;
                }
            }
            catch
            {
                // Missing one input is harmless; an exception here would interrupt the scroll itself.
            }
        }

        /// <summary>Finds ScrollRects after a refresh, then checks them after the game's late layout work.</summary>
        void LateUpdate()
        {
            try
            {
                if (_entries.Count == 0)
                {
                    if (_scansLeft > 0 && Time.unscaledTime >= _nextScan)
                    {
                        _scansLeft--;
                        _nextScan = Time.unscaledTime + 1f;
                        Scan();
                    }

                    if (_entries.Count > 0)
                    {
                        // Found: the scans left over must not run when the lobby is torn down for a match.
                        _scansLeft = 0;
                    }
                    else
                    {
                        if (_scansLeft == 0)
                        {
                            Diag.LogFew("lobby-scroll-idle", "nothing to watch, switched off", 10);
                            enabled = false;
                        }

                        return;
                    }
                }

                Check(true);
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
                enabled = false;
                ReleaseAll();
            }
        }

        /// <summary>Checks again immediately before drawing, after the layout has had a chance to move the content.</summary>
        [HideFromIl2Cpp]
        void OnRender()
        {
            try
            {
                Check(false);
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
                enabled = false;
                ReleaseAll();
            }
        }

        /// <summary>
        /// Checks every entry. The inactive count advances only in LateUpdate (late); the check before drawing is only
        /// for undoing movement before the frame is shown.
        /// </summary>
        [HideFromIl2Cpp]
        void Check(bool late)
        {
            var frame = Time.frameCount;
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                if (entry.Binding == null || entry.Binding.gameObject == null
                    || entry.ScrollRect == null || entry.Content == null)
                {
                    Release(entry);
                    _entries.RemoveAt(i);
                    SyncRenderHandler();
                    continue;
                }

                if (!entry.Binding.gameObject.activeInHierarchy)
                {
                    if (late)
                    {
                        entry.InactiveFrames++;
                        if (entry.InactiveFrames >= 60)
                        {
                            Release(entry);
                            _entries.RemoveAt(i);
                            // A recent refresh may have shown another lobby screen with the rows now.
                            _scansLeft = _lastRefreshFrame > frame - 60 ? 3 : 0;
                            Diag.LogFew("lobby-scroll-idle", "list gone for 60 frames, let go", 10);
                            SyncRenderHandler();
                        }
                    }

                    continue;
                }

                entry.InactiveFrames = 0;
                var contentHeight = entry.Content.rect.height;
                var view = ViewRect(entry.ScrollRect);
                var viewHeight = view == null ? 0 : view.rect.height;
                var y = entry.Content.anchoredPosition.y;
                var scrollbar = entry.ScrollRect.verticalScrollbar;
                // Before the first input, follow everything: an unhooked scroll path must not leave the list stuck.
                var player = !_inputSeen || frame - _playerFrame <= 1
                    || (scrollbar != null && scrollbar.isPointerDownAndNotDragging);
                if (contentHeight <= 0 || viewHeight <= 0)
                {
                    continue;
                }

                var max = contentHeight - viewHeight;
                var value = entry.Memory.Observe(y, max, player, frame);
                if (!value.HasValue)
                {
                    continue;
                }

                entry.ScrollRect.StopMovement();
                var position = entry.Content.anchoredPosition;
                position.y = value.Value;
                entry.Content.anchoredPosition = position;
                Diag.LogFew("lobby-scroll", "put back from " + y + " to " + value.Value, 10);
            }
        }

        /// <summary>
        /// Takes one snapshot of all list bindings. This is deliberately the only Find call: repeating it for each
        /// binding or refresh made the game freeze for seconds.
        /// </summary>
        [HideFromIl2Cpp]
        void Scan()
        {
            var bindings = UnityEngine.Object.FindObjectsOfType<ListBinding>(true);
            foreach (var binding in bindings)
            {
                if (binding == null || binding.gameObject == null)
                {
                    continue;
                }

                var source = binding.ItemsSourceList;
                if (source == null || source.Pointer != _rowsPointer || !binding.gameObject.activeInHierarchy)
                {
                    continue;
                }

                var scrollRects = new List<ScrollRect>();
                var current = binding.transform;
                while (current != null)
                {
                    var component = current.GetComponent(Il2CppType.Of<ScrollRect>());
                    if (component != null)
                    {
                        var scrollRect = component.TryCast<ScrollRect>();
                        if (scrollRect != null)
                        {
                            scrollRects.Add(scrollRect);
                        }
                    }

                    current = current.parent;
                }

                foreach (var scrollRect in scrollRects)
                {
                    if (scrollRect == null || scrollRect.content == null || Contains(scrollRect))
                    {
                        continue;
                    }

                    var content = scrollRect.content;
                    _entries.Add(new Entry
                    {
                        Binding = binding,
                        ScrollRect = scrollRect,
                        Content = content,
                    });
                    SyncRenderHandler();
                    Diag.LogFew("lobby-scroll", "watching " + scrollRect.name, 10);
                }
            }
        }

        /// <summary>Finds an existing entry by native pointer, never by wrapper equality.</summary>
        [HideFromIl2Cpp]
        bool Contains(ScrollRect scrollRect)
        {
            foreach (var entry in _entries)
            {
                if (entry.ScrollRect != null && entry.ScrollRect.Pointer == scrollRect.Pointer)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The viewport, falling back to the ScrollRect itself when the game has no separate viewport.</summary>
        [HideFromIl2Cpp]
        RectTransform ViewRect(ScrollRect scrollRect)
        {
            return scrollRect.viewport != null ? scrollRect.viewport : scrollRect.transform.TryCast<RectTransform>();
        }

        /// <summary>Keeps the render callback subscribed exactly while there is at least one entry to check.</summary>
        [HideFromIl2Cpp]
        void SyncRenderHandler()
        {
            if (_entries.Count > 0 && !_renderSubscribed)
            {
                // Set the flag first so a creation or subscription failure is not retried every frame.
                _renderSubscribed = true;
                try
                {
                    if (_renderHandler == null)
                    {
                        _renderAction = OnRender;
                        _renderHandler = (Canvas.WillRenderCanvases)_renderAction;
                    }

                    Canvas.willRenderCanvases += _renderHandler;
                }
                catch (Exception e)
                {
                    // LateUpdate still checks the entries if the render callback cannot be installed.
                    Diag.LogFew("lobby-error", e.ToString(), 5);
                }
            }
            else if (_entries.Count == 0 && _renderSubscribed)
            {
                try
                {
                    if (_renderHandler != null)
                    {
                        Canvas.willRenderCanvases -= _renderHandler;
                    }

                    _renderSubscribed = false;
                }
                catch (Exception e)
                {
                    Diag.LogFew("lobby-error", e.ToString(), 5);
                }
            }
        }

        /// <summary>Puts the content back at the top for the next lobby opening; no game setting is changed.</summary>
        [HideFromIl2Cpp]
        void Release(Entry entry)
        {
            try
            {
                if (entry.Content != null)
                {
                    var position = entry.Content.anchoredPosition;
                    position.y = 0;
                    entry.Content.anchoredPosition = position;
                }
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
            }
        }

        /// <summary>Releases every entry and always clears the list and render subscription, even after an error.</summary>
        [HideFromIl2Cpp]
        void ReleaseAll()
        {
            try
            {
                foreach (var entry in _entries)
                {
                    Release(entry);
                }
            }
            catch (Exception e)
            {
                Diag.LogFew("lobby-error", e.ToString(), 5);
            }
            finally
            {
                _entries.Clear();
                try
                {
                    SyncRenderHandler();
                }
                catch (Exception e)
                {
                    Diag.LogFew("lobby-error", e.ToString(), 5);
                }
            }
        }
    }
}
