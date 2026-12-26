#region "copyright"

/*
    Copyright © 2025 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.Collections.Generic;
using System.Linq;

namespace System.Windows {

    /// <summary>
    /// Platform-agnostic dialog service for tracking and managing dialogs
    /// Works on both Windows (WPF) and Linux (headless)
    /// </summary>
    public static class DialogService {

        private static readonly object _lock = new object();
        private static readonly Dictionary<int, DialogInfo> _activeDialogs = new Dictionary<int, DialogInfo>();
        private static int _nextDialogId = 1;

        /// <summary>
        /// Information about a dialog
        /// </summary>
        public class DialogInfo {
            public int DialogId { get; set; }
            public string Title { get; set; }
            public string Message { get; set; }
            public string ContentType { get; set; }
            public DateTime CreatedAt { get; set; }
            public Dictionary<string, object> Content { get; set; }
            public List<ButtonInfo> Buttons { get; set; }
            public object DataContext { get; set; }
            public Action<bool> ResultCallback { get; set; }

            /// <summary>
            /// True for a dialog VM that closes itself (raises its own "RequestClose" event, which flows through
            /// IWindowService.Close() to DialogService.CloseDialog — see WindowService.ShowViaDialogService, which
            /// sets this). For these, ClickButton must NOT force-close after every button: some of their commands
            /// are intentionally non-terminal (e.g. FrameReviewVMBase's Prev/Next/Fit page through frames without
            /// closing the review dialog) and only the VM itself knows which click should end the dialog.
            /// False (the default) preserves the original behavior — every button click closes the dialog — which
            /// is correct for VMs that never signal their own close (the generic OK/Cancel-style dialogs, and the
            /// single dead "Cancel" fallback button).
            /// </summary>
            public bool SelfClosing { get; set; }

            public DialogInfo() {
                Content = new Dictionary<string, object>();
                Buttons = new List<ButtonInfo>();
                CreatedAt = DateTime.Now;
            }
        }

        /// <summary>
        /// Button information
        /// </summary>
        public class ButtonInfo {
            public string Name { get; set; }
            public string Text { get; set; }
            public bool IsDefault { get; set; }
            public bool IsCancel { get; set; }
            public Action OnClick { get; set; }
        }

        /// <summary>
        /// Register a new dialog
        /// </summary>
        public static int RegisterDialog(string title, string message, string contentType = null, object dataContext = null, Action<bool> resultCallback = null) {
            lock (_lock) {
                int dialogId = _nextDialogId++;

                var dialog = new DialogInfo {
                    DialogId = dialogId,
                    Title = title ?? "",
                    Message = message ?? "",
                    ContentType = contentType ?? "GenericDialog",
                    DataContext = dataContext,
                    ResultCallback = resultCallback
                };

                _activeDialogs[dialogId] = dialog;

                return dialogId;
            }
        }

        /// <summary>
        /// Register a dialog with detailed information
        /// </summary>
        public static int RegisterDialog(DialogInfo dialog) {
            lock (_lock) {
                if (dialog.DialogId == 0) {
                    dialog.DialogId = _nextDialogId++;
                }

                _activeDialogs[dialog.DialogId] = dialog;

                return dialog.DialogId;
            }
        }

        /// <summary>
        /// Add a button to a dialog
        /// </summary>
        public static void AddButton(int dialogId, string name, string text, bool isDefault = false, bool isCancel = false, Action onClick = null) {
            lock (_lock) {
                if (_activeDialogs.TryGetValue(dialogId, out var dialog)) {
                    dialog.Buttons.Add(new ButtonInfo {
                        Name = name,
                        Text = text,
                        IsDefault = isDefault,
                        IsCancel = isCancel,
                        OnClick = onClick
                    });
                }
            }
        }

        /// <summary>
        /// Update dialog content
        /// </summary>
        public static void UpdateDialogContent(int dialogId, Dictionary<string, object> content) {
            lock (_lock) {
                if (_activeDialogs.TryGetValue(dialogId, out var dialog)) {
                    foreach (var kvp in content) {
                        dialog.Content[kvp.Key] = kvp.Value;
                    }
                }
            }
        }

        /// <summary>
        /// Update dialog message/status
        /// </summary>
        public static void UpdateDialogMessage(int dialogId, string message) {
            lock (_lock) {
                if (_activeDialogs.TryGetValue(dialogId, out var dialog)) {
                    dialog.Message = message;
                    dialog.Content["Message"] = message;
                }
            }
        }

        /// <summary>
        /// Close a dialog with result
        /// </summary>
        public static bool CloseDialog(int dialogId, bool result = true) {
            string contentType = null;
            object dataContext = null;
            Action<bool> resultCallback = null;
            bool hasOtherActiveDialogs = false;
            int closedThroughDialogId = dialogId;
            lock (_lock) {
                if (_activeDialogs.TryGetValue(dialogId, out var dialog)) {
                    contentType = dialog.ContentType;
                    dataContext = dialog.DataContext;
                    resultCallback = dialog.ResultCallback;

                    _activeDialogs.Remove(dialogId);

                    // Check if another dialog of the same ContentType is still active.
                    // This happens when a second operation of the same type was started before
                    // the first one finished (e.g. a new slew+center cancels the previous one).
                    // In that case, do NOT broadcast ClearDialog – the second operation's dialog
                    // is still alive and should remain visible in the frontend.
                    hasOtherActiveDialogs = _activeDialogs.Values.Any(d => d.ContentType == contentType);

                    // Without another one, every dialog of this type registered until now is closed. Fixed here, not when the
                    // clear below runs: a dialog registered in between has a higher id and must not be cleared with this one.
                    closedThroughDialogId = Math.Max(dialogId, _nextDialogId - 1);
                }
            }

            // Invoke the user callback outside the lock (mirrors ClickButton): a callback that
            // blocks on work in another thread which itself touches DialogService would
            // otherwise deadlock, and any reentrant call would run against a half-updated state.
            resultCallback?.Invoke(result);

            // Clean up event handlers for this content
            if (dataContext != null) {
                CleanupEventHandlers(dataContext);
            }
            
            if (contentType == null) {
                return false;
            }

            // Broadcast close event via SignalR (outside lock to avoid deadlock),
            // but only when no other dialog of the same ContentType is still active.
            // If another dialog of the same type is running (e.g. a new slew+center was
            // started before the first one finished), skip the ClearDialog broadcast so
            // the frontend dialog stays open for the new operation.
            if (!hasOtherActiveDialogs) {
                _ = System.Threading.Tasks.Task.Run(async () => {
                    try {
                        // Try to use the DialogBroadcaster directly
                        var broadcasterType = System.Type.GetType("NINA.Core.SignalR.DialogBroadcaster, NINA.Core");
                        if (broadcasterType != null) {
                            var instanceProp = broadcasterType.GetProperty("Instance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                            var broadcaster = instanceProp?.GetValue(null);
                            if (broadcaster != null) {
                                var clearMethod = broadcasterType.GetMethod("ClearClosedDialogsAsync");
                                if (clearMethod != null) {
                                    var task = clearMethod.Invoke(broadcaster, new object[] { contentType, closedThroughDialogId }) as System.Threading.Tasks.Task;
                                    if (task != null) {
                                        await task;
                                    }
                                }
                            }
                        }
                    } catch (Exception ex) {
                        // Silently fail - logging already handled by broadcaster
                    }
                });
            }

            return true;
        }

        /// <summary>
        /// Click a button on a dialog
        /// </summary>
        public static bool ClickButton(int dialogId, string buttonName) {
            Action onClick = null;
            bool isCancel = false;
            bool selfClosing = false;
            bool found = false;

            lock (_lock) {
                if (_activeDialogs.TryGetValue(dialogId, out var dialog)) {
                    var button = dialog.Buttons.FirstOrDefault(b =>
                        string.Equals(b.Name, buttonName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(b.Text, buttonName, StringComparison.OrdinalIgnoreCase));

                    if (button != null) {
                        onClick = button.OnClick;
                        isCancel = button.IsCancel;
                        selfClosing = dialog.SelfClosing;
                        found = true;
                    }
                }
            }

            if (found) {
                // Invoke user callback outside the lock to prevent deadlocks
                onClick?.Invoke();

                // A self-closing dialog's own command is responsible for ending the dialog (it raises the VM's
                // RequestClose, which flows through IWindowService.Close() to CloseDialog) — some of its buttons
                // are intentionally non-terminal (e.g. paging Prev/Next in a frame-review dialog) and must NOT
                // close just because they were clicked. Force-closing here would undo that distinction. For every
                // other dialog (the generic OK/Cancel-style ones, and the single dead "Cancel" fallback button),
                // nothing else will ever close it, so this call remains the only thing that does.
                if (!selfClosing) {
                    CloseDialog(dialogId, !isCancel);
                }
            }

            return found;
        }

        /// <summary>
        /// Get all active dialogs
        /// </summary>
        public static List<DialogInfo> GetAllDialogs() {
            lock (_lock) {
                // Return copies without the callback references (not serializable)
                return _activeDialogs.Values.Select(d => new DialogInfo {
                    DialogId = d.DialogId,
                    Title = d.Title,
                    Message = d.Message,
                    ContentType = d.ContentType,
                    CreatedAt = d.CreatedAt,
                    Content = new Dictionary<string, object>(d.Content),
                    Buttons = d.Buttons.Select(b => new ButtonInfo {
                        Name = b.Name,
                        Text = b.Text,
                        IsDefault = b.IsDefault,
                        IsCancel = b.IsCancel
                    }).ToList(),
                    DataContext = d.DataContext // Include DataContext for plugin compatibility
                }).ToList();
            }
        }

        /// <summary>
        /// Get a specific dialog by ID
        /// </summary>
        public static DialogInfo GetDialog(int dialogId) {
            lock (_lock) {
                if (_activeDialogs.TryGetValue(dialogId, out var dialog)) {
                    // Return a copy
                    return new DialogInfo {
                        DialogId = dialog.DialogId,
                        Title = dialog.Title,
                        Message = dialog.Message,
                        ContentType = dialog.ContentType,
                        CreatedAt = dialog.CreatedAt,
                        Content = new Dictionary<string, object>(dialog.Content),
                        Buttons = dialog.Buttons.Select(b => new ButtonInfo {
                            Name = b.Name,
                            Text = b.Text,
                            IsDefault = b.IsDefault,
                            IsCancel = b.IsCancel
                        }).ToList()
                    };
                }
                return null;
            }
        }

        /// <summary>
        /// Get count of active dialogs
        /// </summary>
        public static int GetDialogCount() {
            lock (_lock) {
                return _activeDialogs.Count;
            }
        }

        /// <summary>
        /// Close all dialogs
        /// </summary>
        public static int CloseAllDialogs(bool result = true) {
            List<int> dialogIds;
            int count;
            lock (_lock) {
                count = _activeDialogs.Count;
                dialogIds = _activeDialogs.Keys.ToList();
            }

            // Close outside the lock — CloseDialog acquires _lock itself
            foreach (var id in dialogIds) {
                CloseDialog(id, result);
            }

            return count;
        }

        /// <summary>
        /// Get dialogs by content type
        /// </summary>
        public static List<DialogInfo> GetDialogsByType(string contentType) {
            lock (_lock) {
                return _activeDialogs.Values
                    .Where(d => d.ContentType?.Contains(contentType, StringComparison.OrdinalIgnoreCase) == true)
                    .Select(d => new DialogInfo {
                        DialogId = d.DialogId,
                        Title = d.Title,
                        Message = d.Message,
                        ContentType = d.ContentType,
                        CreatedAt = d.CreatedAt,
                        Content = new Dictionary<string, object>(d.Content),
                        Buttons = d.Buttons.Select(b => new ButtonInfo {
                            Name = b.Name,
                            Text = b.Text,
                            IsDefault = b.IsDefault,
                            IsCancel = b.IsCancel
                        }).ToList()
                    }).ToList();
            }
        }

        /// <summary>
        /// Clean up event handlers for a content object
        /// Called by WindowService through reflection
        /// </summary>
        internal static void CleanupEventHandlers(object content) {
            if (content == null) return;
            
            try {
                // Use reflection to call WindowService.CleanupEventHandlersForContent
                var windowServiceType = System.Type.GetType("NINA.Core.Utility.WindowService.WindowService, NINA.Core");
                if (windowServiceType != null) {
                    var method = windowServiceType.GetMethod("CleanupEventHandlersForContent", 
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    if (method != null) {
                        method.Invoke(null, new object[] { content });
                    }
                }
            } catch {
                // Silently ignore cleanup failures
            }
        }

        /// <summary>
        /// Check if running in headless mode (no WPF UI)
        /// Detects Unix/Linux environment for headless operation
        /// </summary>
        public static bool IsHeadless() {
            // On Linux, we're always in headless mode
            var isUnix = Environment.OSVersion.Platform == PlatformID.Unix;
            return isUnix;
        }
    }
}
