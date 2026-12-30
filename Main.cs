using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.Networking;

namespace SupermarketSSCoopChatMod
{
    [BepInPlugin("com.sarkrista.sscoopchat", "SS Coop Chat", "1.0.1")]
    public class ChatPlugin : BasePlugin
    {
        public static ChatPlugin Instance;

        public override void Load()
        {
            Instance = this;
            Application.runInBackground = true;
            Harmony.CreateAndPatchAll(typeof(KeyboardBlockPatch));
            Harmony.CreateAndPatchAll(typeof(LegacyInputBlockPatch));
            AddComponent<ChatBehaviour>();
            Log.LogInfo("[SSCoopChatMod] v1.0.1 Loaded!");
        }
    }

    [HarmonyPatch(typeof(ButtonControl))]
    internal static class KeyboardBlockPatch
    {
        [HarmonyPatch(nameof(ButtonControl.isPressed), MethodType.Getter)]
        [HarmonyPrefix]
        private static bool PrefixIsPressed(ButtonControl __instance, ref bool __result)
        {
            if (!ChatBehaviour.ShouldBlockExternalKeyboard || ChatBehaviour.IsReadingForChat)
                return true;

            if (__instance.device is Keyboard)
            {
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPatch(nameof(ButtonControl.wasPressedThisFrame), MethodType.Getter)]
        [HarmonyPrefix]
        private static bool PrefixWasPressed(ButtonControl __instance, ref bool __result)
        {
            if (!ChatBehaviour.ShouldBlockExternalKeyboard || ChatBehaviour.IsReadingForChat)
                return true;

            if (__instance.device is Keyboard)
            {
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPatch(nameof(ButtonControl.wasReleasedThisFrame), MethodType.Getter)]
        [HarmonyPrefix]
        private static bool PrefixWasReleased(ButtonControl __instance, ref bool __result)
        {
            if (!ChatBehaviour.ShouldBlockExternalKeyboard || ChatBehaviour.IsReadingForChat)
                return true;

            if (__instance.device is Keyboard)
            {
                __result = false;
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(Input))]
    internal static class LegacyInputBlockPatch
    {
        [HarmonyPatch(nameof(Input.GetKeyDown), new[] { typeof(KeyCode) })]
        [HarmonyPrefix]
        private static bool PrefixGetKeyDown(KeyCode key, ref bool __result)
        {
            if (!ChatBehaviour.ShouldBlockExternalKeyboard || ChatBehaviour.IsReadingForChat)
                return true;

            __result = false;
            return false;
        }

        [HarmonyPatch(nameof(Input.GetKey), new[] { typeof(KeyCode) })]
        [HarmonyPrefix]
        private static bool PrefixGetKey(KeyCode key, ref bool __result)
        {
            if (!ChatBehaviour.ShouldBlockExternalKeyboard || ChatBehaviour.IsReadingForChat)
                return true;

            __result = false;
            return false;
        }
    }

    public class ChatBehaviour : MonoBehaviour
    {
        private class ChatEntry
        {
            public string FullText;
        }

        private class VisualLine
        {
            public int EntryIndex;
            public string LineText;
            public bool IsFirstLineOfEntry;
        }

        public const byte ChatEventCode = 155;
        public const byte AudioEventCode = 156;

        public static ChatBehaviour Instance { get; private set; }
        public static bool IsChatOpen { get; private set; }
        public static bool IsReadingForChat { get; private set; }
        public static bool ShouldBlockExternalKeyboard => IsChatOpen || (Instance != null && Instance._restoreInputPending);

        private Rect _windowRect = new Rect(20f, 600f, 540f, 280f);
        private bool _hasSavedPosition;
        private int _fontSize = 15;
        private bool _manualFontSize;
        private Key _openChatKey = Key.F7;
        private string _configPath;

        private AudioSource _audioSource;
        private Coroutine _audioCoroutine;
        private UnityWebRequest _activeAudioReq;
        private float _audioVolume = 0.5f;

        private static readonly Color BgColor = new Color(0.05f, 0.09f, 0.17f, 0.72f);
        private static readonly Color HeaderBgColor = new Color(0.08f, 0.14f, 0.26f, 0.80f);
        private static readonly Color InputBgColor = new Color(0.03f, 0.06f, 0.12f, 0.85f);
        private static readonly Color BorderColor = new Color(0.28f, 0.45f, 0.72f, 0.65f);
        private static readonly Color SelectionColor = new Color(0.26f, 0.52f, 0.90f, 0.60f);
        private static readonly Color BtnColor = new Color(0.14f, 0.25f, 0.44f, 0.80f);
        private static readonly Color BtnHoverColor = new Color(0.24f, 0.42f, 0.70f, 0.95f);
        private static readonly Color TextColor = new Color(0.89f, 0.95f, 1.00f, 1.00f);
        private static readonly Color MutedTextColor = new Color(0.68f, 0.80f, 0.96f, 0.90f);

        private static readonly string[] QuickSymbols = { "☺", "♥", "★", "♪", "☀", "♦", "✔", "✖" };

        private string _input = "";
        private int _caretPos;
        private int _selAnchor = -1;
        private bool _isDraggingInputSel;

        private int _histSelLine = -1;
        private int _histSelAnchorChar = -1;
        private int _histSelCaretChar = -1;
        private bool _isDraggingHistSel;
        private readonly List<VisualLine> _lastRenderedLines = new();

        private bool _isDraggingWindow;
        private Vector2 _dragOffset;
        private bool _isResizingWindow;
        private Vector2 _resizeStartMouse;
        private Rect _resizeStartRect;

        private KeyControl _heldKeyControl;
        private uint _heldVkCode;
        private bool _heldIsSpace;
        private float _keyRepeatTimer;

        private string _altCodeBuffer = "";
        private bool _wasAltHeld;

        private readonly List<ChatEntry> _messages = new();
        private readonly List<string> _sentHistory = new();
        private int _historyIndex = -1;
        private string _savedDraft = "";

        private int _scrollOffset;
        private float _lastMessageTime;
        private string _copyToast = "";
        private float _copyToastTime;
        private float GetLineHeight() => Mathf.Ceil(_fontSize * 1.42f) + 3f;

        private bool _prevCursorVisible;
        private CursorLockMode _prevCursorLockState;
        private bool _didDisablePlayerControl;

        private readonly List<InputActionMap> _disabledActionMaps = new();
        private bool _restoreInputPending;
        private int _restoreDelayFrames;
        private bool _warmedUp;

        private bool _skipFirstFrame;
        private bool _hookedPhoton;
        private float _backspaceTimer;
        private float _arrowTimer;
        private PlayerController _cachedController;
        private CharacterController _cachedCharController;
        private float _fallVelocity;
        private Texture2D _whiteTex;
        private GUIContent _tempContent;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll")]
        private static extern bool GetKeyboardState(byte[] lpKeyState);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyEx(uint uCode, uint uMapType, IntPtr dwhkl);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);

        [DllImport("user32.dll")]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll")]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr hMem);

        private const uint CF_UNICODETEXT = 13;

        public ChatBehaviour(IntPtr ptr) : base(ptr) { }

        private void Awake()
        {
            Instance = this;
            _configPath = Path.Combine(Paths.ConfigPath, "SupermarketSimChat.ini");
            LoadSettings();
            if (!_hasSavedPosition)
            {
                UpdateAutoScaleFontSize();
                _windowRect = new Rect(20f, Screen.height - 320f, Mathf.Max(520f, Screen.width * 0.28f), 300f);
            }
            EnsureTexture();
            InitAudioSource();
        }

        private void InitAudioSource()
        {
            var audioObj = new GameObject("SMS_ChatGlobalAudio");
            DontDestroyOnLoad(audioObj);
            _audioSource = audioObj.AddComponent<AudioSource>();
            _audioSource.spatialBlend = 0f;
            _audioSource.playOnAwake = false;
            _audioSource.volume = _audioVolume;
        }

        private void WarmupSystems()
        {
            if (_warmedUp)
                return;
            _warmedUp = true;
            try { var _ = InputSystem.ListEnabledActions(); } catch { }
            try { TranslateVkToUnicode(0x41); } catch { }
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    SaveSettings();
                    return;
                }

                bool hasKeySetting = false;
                foreach (string rawLine in File.ReadAllLines(_configPath))
                {
                    string[] kv = rawLine.Split('=');
                    if (kv.Length != 2)
                        continue;

                    string k = kv[0].Trim();
                    string v = kv[1].Trim();

                    if (k == "X" && float.TryParse(v, out float x))
                    {
                        _windowRect.x = x;
                        _hasSavedPosition = true;
                    }
                    else if (k == "Y" && float.TryParse(v, out float y))
                    {
                        _windowRect.y = y;
                        _hasSavedPosition = true;
                    }
                    else if (k == "W" && float.TryParse(v, out float w))
                        _windowRect.width = Mathf.Clamp(w, 340f, Screen.width - 20f);
                    else if (k == "H" && float.TryParse(v, out float h))
                        _windowRect.height = Mathf.Clamp(h, 160f, Screen.height - 20f);
                    else if (k == "FontSize" && int.TryParse(v, out int fs))
                    {
                        _fontSize = Mathf.Clamp(fs, 10, 30);
                    }
                    else if (k == "ManualFont" && bool.TryParse(v, out bool mf))
                    {
                        _manualFontSize = mf;
                    }
                    else if (k == "OpenKey" && TryParseKey(v, out Key parsedKey))
                    {
                        _openChatKey = parsedKey;
                        hasKeySetting = true;
                    }
                    else if (k == "Volume" && float.TryParse(v, out float vol))
                    {
                        _audioVolume = Mathf.Clamp01(vol);
                    }
                }

                if (!hasKeySetting)
                    SaveSettings();

                ClampWindowToScreen();
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                string[] lines =
                {
                    $"X={Mathf.RoundToInt(_windowRect.x)}",
                    $"Y={Mathf.RoundToInt(_windowRect.y)}",
                    $"W={Mathf.RoundToInt(_windowRect.width)}",
                    $"H={Mathf.RoundToInt(_windowRect.height)}",
                    $"FontSize={_fontSize}",
                    $"ManualFont={_manualFontSize}",
                    $"OpenKey={_openChatKey}",
                    $"Volume={_audioVolume:F2}"
                };
                File.WriteAllLines(_configPath, lines);
            }
            catch { }
        }

        private static bool TryParseKey(string value, out Key key)
        {
            key = Key.None;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            if (Enum.TryParse(value.Trim(), true, out Key parsed) &&
                parsed != Key.None &&
                parsed != Key.Escape &&
                parsed != Key.LeftWindows &&
                parsed != Key.RightWindows &&
                parsed != Key.ContextMenu)
            {
                key = parsed;
                return true;
            }

            return false;
        }

        private KeyControl GetOpenKeyControl(Keyboard kb)
        {
            if (kb == null || _openChatKey == Key.None)
                return null;

            try
            {
                return kb[_openChatKey];
            }
            catch
            {
                return null;
            }
        }

        private void ClampWindowToScreen()
        {
            _windowRect.width = Mathf.Clamp(_windowRect.width, 340f, Mathf.Max(360f, Screen.width - 20f));
            _windowRect.height = Mathf.Clamp(_windowRect.height, 160f, Mathf.Max(180f, Screen.height - 20f));
            _windowRect.x = Mathf.Clamp(_windowRect.x, 0f, Mathf.Max(0f, Screen.width - _windowRect.width));
            _windowRect.y = Mathf.Clamp(_windowRect.y, 0f, Mathf.Max(0f, Screen.height - _windowRect.height));
        }

        private void UpdateAutoScaleFontSize()
        {
            if (_manualFontSize)
                return;

            int scaled = Mathf.RoundToInt(Screen.height / 68f);
            _fontSize = Mathf.Clamp(scaled, 12, 26);
        }

        private void Update()
        {
            if (!_warmedUp && Time.unscaledTime > 2f)
                WarmupSystems();

            if (_restoreInputPending)
            {
                IsReadingForChat = true;
                bool closeKeysStillDown = false;
                try
                {
                    var curKb = Keyboard.current;
                    if (curKb != null)
                    {
                        bool escDown = curKb.escapeKey != null && curKb.escapeKey.isPressed;
                        bool enterDown = (curKb.enterKey != null && curKb.enterKey.isPressed) ||
                                         (curKb.numpadEnterKey != null && curKb.numpadEnterKey.isPressed);
                        var openCtrl = GetOpenKeyControl(curKb);
                        bool openKeyDown = openCtrl != null && openCtrl.isPressed;
                        closeKeysStillDown = escDown || enterDown || openKeyDown;
                    }
                }
                finally
                {
                    IsReadingForChat = false;
                }

                if (!closeKeysStillDown)
                {
                    if (_restoreDelayFrames > 0)
                        _restoreDelayFrames--;
                    else
                    {
                        _restoreInputPending = false;
                        RestoreAllGameActionMaps();
                    }
                }
            }

            if (!_hookedPhoton && PhotonNetwork.NetworkingClient != null)
            {
                try
                {
                    PhotonNetwork.NetworkingClient.EventReceived += (Il2CppSystem.Action<EventData>)OnPhotonEvent;
                    _hookedPhoton = true;
                }
                catch { }
            }

            var kb = Keyboard.current;
            if (kb == null)
                return;

            IsReadingForChat = true;
            try
            {
                var openKeyCtrl = GetOpenKeyControl(kb);

                if (!IsChatOpen)
                {
                    if (!_restoreInputPending && openKeyCtrl != null && openKeyCtrl.wasPressedThisFrame)
                        OpenChat();

                    return;
                }

                if (_skipFirstFrame)
                {
                    _skipFirstFrame = false;
                    return;
                }

                if (kb.escapeKey.wasPressedThisFrame)
                {
                    CloseChat();
                    return;
                }

                if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
                {
                    if (!string.IsNullOrWhiteSpace(_input))
                        ProcessSubmittedInput(_input.Trim());

                    SetInputText("");
                    _historyIndex = -1;
                    _savedDraft = "";
                    CloseChat();
                    return;
                }

                HandleScroll();
                HandleShortcutsAndNavigation(kb);
                HandleAltCodes(kb);
                HandleBackspaceAndDelete(kb);

                bool ctrl = IsCtrlPressed(kb);
                bool alt = IsAltPressed(kb);
                if (!ctrl && !alt)
                    HandleTypedKeysWithRepeat(kb);
                else
                {
                    _heldKeyControl = null;
                    _heldIsSpace = false;
                }
            }
            finally
            {
                IsReadingForChat = false;
            }
        }

        private bool IsCtrlPressed(Keyboard kb) =>
            (kb.leftCtrlKey != null && kb.leftCtrlKey.isPressed) ||
            (kb.rightCtrlKey != null && kb.rightCtrlKey.isPressed);

        private bool IsShiftPressed(Keyboard kb) =>
            (kb.leftShiftKey != null && kb.leftShiftKey.isPressed) ||
            (kb.rightShiftKey != null && kb.rightShiftKey.isPressed);

        private bool IsAltPressed(Keyboard kb) =>
            (kb.leftAltKey != null && kb.leftAltKey.isPressed) ||
            (kb.rightAltKey != null && kb.rightAltKey.isPressed);

        private void LateUpdate()
        {
            if (!IsChatOpen)
                return;

            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;

            try
            {
                if (_cachedController != null)
                {
                    if (_cachedCharController == null)
                        _cachedCharController = _cachedController.GetComponent<CharacterController>();

                    if (_cachedCharController != null && _cachedCharController.enabled && !_cachedCharController.isGrounded)
                    {
                        _fallVelocity += Physics.gravity.y * Time.deltaTime;
                        _cachedCharController.Move(new Vector3(0f, _fallVelocity * Time.deltaTime, 0f));
                    }
                    else
                        _fallVelocity = -2f;
                }
            }
            catch { }
        }

        private void DisableAllGameActionMaps()
        {
            _disabledActionMaps.Clear();
            try
            {
                var enabledActions = InputSystem.ListEnabledActions();
                for (int i = 0; i < enabledActions.Count; i++)
                {
                    var map = enabledActions[i]?.actionMap;
                    if (map != null && map.enabled && !_disabledActionMaps.Contains(map))
                    {
                        map.Disable();
                        _disabledActionMaps.Add(map);
                    }
                }
            }
            catch { }
        }

        private void RestoreAllGameActionMaps()
        {
            for (int i = 0; i < _disabledActionMaps.Count; i++)
            {
                try
                {
                    _disabledActionMaps[i]?.Enable();
                }
                catch { }
            }
            _disabledActionMaps.Clear();
        }

        private void HandleScroll()
        {
            if (Mouse.current == null)
                return;

            float scrollY = Mouse.current.scroll.ReadValue().y;
            if (Mathf.Abs(scrollY) > 0.01f)
            {
                int maxOffset = Math.Max(0, _lastRenderedLines.Count - GetVisibleLineCapacity());
                _scrollOffset = scrollY > 0 ? Math.Min(maxOffset, _scrollOffset + 1) : Math.Max(0, _scrollOffset - 1);
            }
        }

        private void HandleShortcutsAndNavigation(Keyboard kb)
        {
            bool ctrl = IsCtrlPressed(kb);
            bool shift = IsShiftPressed(kb);

            if (ctrl && kb.aKey.wasPressedThisFrame)
            {
                ClearHistorySelection();
                if (_input.Length > 0)
                {
                    _selAnchor = 0;
                    _caretPos = _input.Length;
                }
                return;
            }

            if (ctrl && kb.cKey.wasPressedThisFrame)
            {
                if (HasHistorySelection())
                {
                    string histSelected = GetSelectedHistoryText();
                    if (!string.IsNullOrEmpty(histSelected))
                    {
                        SetClipboardText(histSelected);
                        ShowToast("Selection copied");
                    }
                }
                else
                {
                    string toCopy = HasInputSelection() ? GetSelectedInputText() : _input;
                    if (!string.IsNullOrEmpty(toCopy))
                    {
                        SetClipboardText(toCopy);
                        ShowToast("Copied");
                    }
                }
                return;
            }

            if (ctrl && kb.xKey.wasPressedThisFrame)
            {
                if (HasInputSelection())
                {
                    SetClipboardText(GetSelectedInputText());
                    DeleteInputSelection();
                    ShowToast("Cut");
                }
                return;
            }

            if (ctrl && kb.vKey.wasPressedThisFrame)
            {
                string clip = GetClipboardText();
                if (!string.IsNullOrEmpty(clip))
                {
                    clip = clip.Replace("\r", "").Replace("\n", " ");
                    InsertTextAtCaret(clip);
                }
                return;
            }

            if (kb.leftArrowKey.wasPressedThisFrame)
            {
                MoveCaret(-1, shift);
                _arrowTimer = 0.35f;
            }
            else if (kb.leftArrowKey.isPressed)
            {
                _arrowTimer -= Time.unscaledDeltaTime;
                if (_arrowTimer <= 0f)
                {
                    MoveCaret(-1, shift);
                    _arrowTimer = 0.04f;
                }
            }

            if (kb.rightArrowKey.wasPressedThisFrame)
            {
                MoveCaret(1, shift);
                _arrowTimer = 0.35f;
            }
            else if (kb.rightArrowKey.isPressed)
            {
                _arrowTimer -= Time.unscaledDeltaTime;
                if (_arrowTimer <= 0f)
                {
                    MoveCaret(1, shift);
                    _arrowTimer = 0.04f;
                }
            }

            if (kb.upArrowKey.wasPressedThisFrame && _sentHistory.Count > 0)
            {
                if (_historyIndex == -1)
                {
                    _savedDraft = _input;
                    _historyIndex = _sentHistory.Count - 1;
                }
                else if (_historyIndex > 0)
                    _historyIndex--;
                SetInputText(_sentHistory[_historyIndex]);
            }
            else if (kb.downArrowKey.wasPressedThisFrame && _historyIndex != -1)
            {
                if (_historyIndex < _sentHistory.Count - 1)
                {
                    _historyIndex++;
                    SetInputText(_sentHistory[_historyIndex]);
                }
                else
                {
                    _historyIndex = -1;
                    SetInputText(_savedDraft);
                }
            }
        }

        private void HandleAltCodes(Keyboard kb)
        {
            if (IsAltPressed(kb))
            {
                _wasAltHeld = true;
                if (kb.numpad0Key.wasPressedThisFrame) _altCodeBuffer += "0";
                if (kb.numpad1Key.wasPressedThisFrame) _altCodeBuffer += "1";
                if (kb.numpad2Key.wasPressedThisFrame) _altCodeBuffer += "2";
                if (kb.numpad3Key.wasPressedThisFrame) _altCodeBuffer += "3";
                if (kb.numpad4Key.wasPressedThisFrame) _altCodeBuffer += "4";
                if (kb.numpad5Key.wasPressedThisFrame) _altCodeBuffer += "5";
                if (kb.numpad6Key.wasPressedThisFrame) _altCodeBuffer += "6";
                if (kb.numpad7Key.wasPressedThisFrame) _altCodeBuffer += "7";
                if (kb.numpad8Key.wasPressedThisFrame) _altCodeBuffer += "8";
                if (kb.numpad9Key.wasPressedThisFrame) _altCodeBuffer += "9";
            }
            else if (_wasAltHeld)
            {
                _wasAltHeld = false;
                if (!string.IsNullOrEmpty(_altCodeBuffer) && int.TryParse(_altCodeBuffer, out int code) && code > 0 && code <= 65535)
                {
                    char c = DecodeAltCode(_altCodeBuffer, code);
                    if (!char.IsControl(c))
                        InsertTextAtCaret(c.ToString());
                }
                _altCodeBuffer = "";
            }
        }

        private char DecodeAltCode(string rawBuffer, int code)
        {
            if (!rawBuffer.StartsWith("0") && code >= 1 && code <= 31)
            {
                string cp437Low = "\0☺☻♥♦♣♠•◘○◙♂♀♪♫☼►◄↕‼¶§▬↨↑↓→←∟↔▲▼";
                if (code < cp437Low.Length)
                    return cp437Low[code];
            }

            if (rawBuffer.StartsWith("0"))
            {
                switch (code)
                {
                    case 133:
                        return '…';
                    case 145:
                        return '‘';
                    case 146:
                        return '’';
                    case 147:
                        return '“';
                    case 148:
                        return '”';
                    case 149:
                        return '•';
                    case 150:
                        return '–';
                    case 151:
                        return '—';
                    case 153:
                        return '™';
                    case 169:
                        return '©';
                    case 171:
                        return '«';
                    case 174:
                        return '®';
                    case 176:
                        return '°';
                    case 177:
                        return '±';
                    case 187:
                        return '»';
                }
                if (code >= 192 && code <= 255)
                    return (char)(0x0410 + (code - 192));
            }

            return (char)code;
        }

        private void HandleBackspaceAndDelete(Keyboard kb)
        {
            if (kb.backspaceKey.wasPressedThisFrame)
            {
                PerformBackspace();
                _backspaceTimer = 0.42f;
            }
            else if (kb.backspaceKey.isPressed)
            {
                _backspaceTimer -= Time.unscaledDeltaTime;
                if (_backspaceTimer <= 0f)
                {
                    PerformBackspace();
                    _backspaceTimer = 0.035f;
                }
            }

            if (kb.deleteKey.wasPressedThisFrame)
            {
                if (HasInputSelection())
                    DeleteInputSelection();
                else if (_caretPos < _input.Length)
                    _input = _input.Remove(_caretPos, 1);
            }
        }

        private void PerformBackspace()
        {
            if (HasInputSelection())
                DeleteInputSelection();
            else if (_caretPos > 0 && _input.Length > 0)
            {
                _input = _input.Remove(_caretPos - 1, 1);
                _caretPos--;
            }
        }

        private void MoveCaret(int delta, bool keepSelection)
        {
            ClearHistorySelection();
            if (keepSelection)
            {
                if (_selAnchor == -1)
                    _selAnchor = _caretPos;
            }
            else
            {
                if (HasInputSelection())
                {
                    GetInputSelectionRange(out int start, out int end);
                    _caretPos = delta < 0 ? start : end;
                    _selAnchor = -1;
                    return;
                }
                _selAnchor = -1;
            }

            _caretPos = Mathf.Clamp(_caretPos + delta, 0, _input.Length);
            if (_selAnchor == _caretPos)
                _selAnchor = -1;
        }

        private bool HasInputSelection() => _selAnchor != -1 && _selAnchor != _caretPos;
        private void GetInputSelectionRange(out int start, out int end) { start = Math.Min(_selAnchor, _caretPos); end = Math.Max(_selAnchor, _caretPos); }
        private string GetSelectedInputText()
        {
            if (!HasInputSelection())
                return "";
            GetInputSelectionRange(out int s, out int e);
            return _input.Substring(s, e - s);
        }
        private void DeleteInputSelection()
        {
            if (!HasInputSelection())
                return;

            GetInputSelectionRange(out int s, out int e);
            _input = _input.Remove(s, e - s);
            _caretPos = s;
            _selAnchor = -1;
        }

        private bool HasHistorySelection() =>
            _histSelLine >= 0 && _histSelLine < _lastRenderedLines.Count &&
            _histSelAnchorChar != -1 && _histSelCaretChar != -1 &&
            _histSelAnchorChar != _histSelCaretChar;

        private void ClearHistorySelection()
        {
            _histSelLine = -1;
            _histSelAnchorChar = -1;
            _histSelCaretChar = -1;
        }

        private string GetSelectedHistoryText()
        {
            if (!HasHistorySelection())
                return "";
            string lineText = _lastRenderedLines[_histSelLine].LineText;
            int s = Mathf.Clamp(Math.Min(_histSelAnchorChar, _histSelCaretChar), 0, lineText.Length);
            int e = Mathf.Clamp(Math.Max(_histSelAnchorChar, _histSelCaretChar), 0, lineText.Length);
            return lineText.Substring(s, e - s);
        }

        private void InsertTextAtCaret(string text)
        {
            ClearHistorySelection();
            if (HasInputSelection())
                DeleteInputSelection();

            int allowed = 512 - _input.Length;
            if (allowed <= 0)
                return;
            if (text.Length > allowed) text = text.Substring(0, allowed);

            _input = _input.Insert(_caretPos, text);
            _caretPos += text.Length;
        }

        private void SetInputText(string text) { _input = text ?? ""; _caretPos = _input.Length; _selAnchor = -1; }

        private void HandleTypedKeysWithRepeat(Keyboard kb)
        {
            if (_heldIsSpace)
            {
                if (kb.spaceKey.isPressed)
                {
                    _keyRepeatTimer -= Time.unscaledDeltaTime;

                    if (_keyRepeatTimer <= 0f)
                    {
                        InsertTextAtCaret(" ");
                        _keyRepeatTimer = 0.035f;
                    }

                    return;
                }
                _heldIsSpace = false;
            }
            else if (_heldKeyControl != null)
            {
                if (_heldKeyControl.isPressed)
                {
                    _keyRepeatTimer -= Time.unscaledDeltaTime;
                    if (_keyRepeatTimer <= 0f)
                    {
                        EmitVkKey(_heldVkCode);
                        _keyRepeatTimer = 0.035f;
                    }
                }
                else
                    _heldKeyControl = null;
            }

            if (kb.spaceKey.wasPressedThisFrame)
            {
                InsertTextAtCaret(" ");
                _heldIsSpace = true;
                _heldKeyControl = null;
                _keyRepeatTimer = 0.42f;
                return;
            }

            CheckVkKey(kb.aKey, 0x41);
            CheckVkKey(kb.bKey, 0x42);
            CheckVkKey(kb.cKey, 0x43);
            CheckVkKey(kb.dKey, 0x44);
            CheckVkKey(kb.eKey, 0x45);
            CheckVkKey(kb.fKey, 0x46);
            CheckVkKey(kb.gKey, 0x47);
            CheckVkKey(kb.hKey, 0x48);
            CheckVkKey(kb.iKey, 0x49);
            CheckVkKey(kb.jKey, 0x4A);
            CheckVkKey(kb.kKey, 0x4B);
            CheckVkKey(kb.lKey, 0x4C);
            CheckVkKey(kb.mKey, 0x4D);
            CheckVkKey(kb.nKey, 0x4E);
            CheckVkKey(kb.oKey, 0x4F);
            CheckVkKey(kb.pKey, 0x50);
            CheckVkKey(kb.qKey, 0x51);
            CheckVkKey(kb.rKey, 0x52);
            CheckVkKey(kb.sKey, 0x53);
            CheckVkKey(kb.tKey, 0x54);
            CheckVkKey(kb.uKey, 0x55);
            CheckVkKey(kb.vKey, 0x56);
            CheckVkKey(kb.wKey, 0x57);
            CheckVkKey(kb.xKey, 0x58);
            CheckVkKey(kb.yKey, 0x59);
            CheckVkKey(kb.zKey, 0x5A);

            CheckVkKey(kb.digit0Key, 0x30);
            CheckVkKey(kb.digit1Key, 0x31);
            CheckVkKey(kb.digit2Key, 0x32);
            CheckVkKey(kb.digit3Key, 0x33);
            CheckVkKey(kb.digit4Key, 0x34);
            CheckVkKey(kb.digit5Key, 0x35);
            CheckVkKey(kb.digit6Key, 0x36);
            CheckVkKey(kb.digit7Key, 0x37);
            CheckVkKey(kb.digit8Key, 0x38);
            CheckVkKey(kb.digit9Key, 0x39);

            CheckVkKey(kb.semicolonKey, 0xBA);
            CheckVkKey(kb.equalsKey, 0xBB);
            CheckVkKey(kb.commaKey, 0xBC);
            CheckVkKey(kb.minusKey, 0xBD);
            CheckVkKey(kb.periodKey, 0xBE);
            CheckVkKey(kb.slashKey, 0xBF);
            CheckVkKey(kb.backquoteKey, 0xC0);
            CheckVkKey(kb.leftBracketKey, 0xDB);
            CheckVkKey(kb.backslashKey, 0xDC);
            CheckVkKey(kb.rightBracketKey, 0xDD);
            CheckVkKey(kb.quoteKey, 0xDE);
        }

        private void CheckVkKey(KeyControl key, uint vkCode)
        {
            if (key == null || !key.wasPressedThisFrame)
                return;

            _heldKeyControl = key;
            _heldVkCode = vkCode;
            _heldIsSpace = false;
            _keyRepeatTimer = 0.42f;
            EmitVkKey(vkCode);
        }

        private void EmitVkKey(uint vkCode)
        {
            string translated = TranslateVkToUnicode(vkCode);
            if (!string.IsNullOrEmpty(translated))
            {
                foreach (char c in translated)
                    if (!char.IsControl(c))
                        InsertTextAtCaret(c.ToString());
            }
        }

        private string TranslateVkToUnicode(uint vkCode)
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                uint threadId = GetWindowThreadProcessId(hwnd, IntPtr.Zero);
                IntPtr layout = GetKeyboardLayout(threadId);
                byte[] keyState = new byte[256];
                GetKeyboardState(keyState);
                if (Keyboard.current != null && IsShiftPressed(Keyboard.current))
                    keyState[0x10] = 0x80;

                uint scanCode = MapVirtualKeyEx(vkCode, 0, layout);
                var sb = new StringBuilder(4);
                int result = ToUnicodeEx(vkCode, scanCode, keyState, sb, sb.Capacity, 0, layout);
                if (result > 0)
                    return sb.ToString();
            }
            catch { }

            return "";
        }

        private void ProcessSubmittedInput(string text)
        {
            if (_sentHistory.Count == 0 || _sentHistory[_sentHistory.Count - 1] != text)
            {
                _sentHistory.Add(text);
                if (_sentHistory.Count > 30) _sentHistory.RemoveAt(0);
            }
            _historyIndex = -1;
            _savedDraft = "";

            if (text.StartsWith("/"))
            {
                HandleCommand(text);
                return;
            }

            SendNetworkMessage(text);
        }

        private void HandleCommand(string cmdText)
        {
            string[] parts = cmdText.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            string cmd = parts[0].ToLowerInvariant();

            if (cmd == "/playlink")
            {
                if (parts.Length >= 2)
                {
                    string url = parts[1].Trim();
                    if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        AddSystemMessage("URL must start with http:// or https://");
                        return;
                    }
                    BroadcastAudioCommand("PLAY", url);
                }
                else
                {
                    AddSystemMessage("Usage: /playlink <url>");
                }
            }
            else if (cmd == "/stopplayback")
            {
                BroadcastAudioCommand("STOP", "");
            }
            else if (cmd == "/volume")
            {
                if (parts.Length >= 2 && int.TryParse(parts[1].Trim(), out int pct))
                {
                    _audioVolume = Mathf.Clamp(pct, 0, 100) / 100f;
                    if (_audioSource != null) _audioSource.volume = _audioVolume;
                    SaveSettings();
                    AddSystemMessage($"Audio volume set to {Mathf.RoundToInt(_audioVolume * 100)}%");
                }
                else
                {
                    AddSystemMessage($"Current volume: {Mathf.RoundToInt(_audioVolume * 100)}%. Usage: /volume <0-100>");
                }
            }
            else if (cmd == "/fontsize")
            {
                if (parts.Length >= 2 && parts[1].Trim().ToLowerInvariant() == "auto")
                {
                    _manualFontSize = false;
                    UpdateAutoScaleFontSize();
                    SaveSettings();
                    AddSystemMessage($"Font size set to auto ({_fontSize}px)");
                }
                else if (parts.Length >= 2 && int.TryParse(parts[1].Trim(), out int size) && size >= 10 && size <= 30)
                {
                    _manualFontSize = true;
                    _fontSize = size;
                    SaveSettings();
                    AddSystemMessage($"Font size set to {_fontSize}px");
                }
                else AddSystemMessage("Usage: /fontsize <10-30 | auto>");
            }
            else if (cmd == "/chatkey")
            {
                if (parts.Length >= 2 && TryParseKey(parts[1].Trim(), out Key newKey))
                {
                    _openChatKey = newKey;
                    SaveSettings();
                    AddSystemMessage($"Open chat key set to {_openChatKey}");
                }
                else AddSystemMessage($"Current key: {_openChatKey}. Usage: /chatkey <F1-F12, T, Y, etc.>");
            }
            else if (cmd == "/chatreset")
            {
                _manualFontSize = false;
                UpdateAutoScaleFontSize();
                _openChatKey = Key.F7;
                _windowRect = new Rect(20f, Screen.height - 320f, Mathf.Max(520f, Screen.width * 0.28f), 300f);
                SaveSettings();
                AddSystemMessage($"Chat position, size, and key ({_openChatKey}) reset to default");
            }
            else
            {
                AddSystemMessage("Commands: /playlink <url>, /stopplayback, /volume <0-100>, /chatkey <key>, /fontsize <10-30 | auto>, /chatreset");
            }
        }

        private void BroadcastAudioCommand(string action, string url)
        {
            string sender = !string.IsNullOrEmpty(PhotonNetwork.NickName) ? PhotonNetwork.NickName : "Player";
            if (action == "PLAY") AddSystemMessage($"{sender} started audio link");
            else if (action == "STOP") AddSystemMessage($"{sender} stopped audio");

            HandleAudioAction(action, url);

            try
            {
                if (PhotonNetwork.InRoom)
                {
                    string packet = $"{sender}\n{action}\n{url}";
                    var options = new RaiseEventOptions { Receivers = ReceiverGroup.Others };
                    PhotonNetwork.RaiseEvent(AudioEventCode, (Il2CppSystem.String)packet, options, SendOptions.SendReliable);
                }
            }
            catch (Exception ex)
            {
                ChatPlugin.Instance.Log.LogError($"[SSCoopChatMod] Audio broadcast failed: {ex}");
            }
        }

        private void HandleAudioAction(string action, string url)
        {
            if (_audioCoroutine != null)
            {
                StopCoroutine(_audioCoroutine);
                _audioCoroutine = null;
            }
            if (_activeAudioReq != null)
            {
                try { _activeAudioReq.Abort(); _activeAudioReq.Dispose(); } catch { }
                _activeAudioReq = null;
            }

            if (action == "STOP")
            {
                if (_audioSource != null) _audioSource.Stop();
                return;
            }

            if (action == "PLAY" && !string.IsNullOrEmpty(url))
            {
                _audioCoroutine = StartCoroutine(ResolveAndPlayAudio(url).WrapToIl2Cpp());
            }
        }

        private IEnumerator ResolveAndPlayAudio(string inputUrl)
        {
            string targetUrl = inputUrl;
            bool isLocalTempFile = false;

            if (IsExtractorPageUrl(inputUrl))
            {
                string ytdlpPath = Path.Combine(Paths.PluginPath, "yt-dlp.exe");
                if (!File.Exists(ytdlpPath))
                    ytdlpPath = Path.Combine(Paths.GameRootPath, "yt-dlp.exe");

                if (!File.Exists(ytdlpPath))
                {
                    AddSystemMessage("YouTube/SC links require yt-dlp.exe in BepInEx\\plugins\\");
                    yield break;
                }

                AddSystemMessage("Downloading & converting via yt-dlp...");
                string tempDir = Path.Combine(Path.GetTempPath(), "SMSChatAudio");
                Directory.CreateDirectory(tempDir);
                string tempBase = Path.Combine(tempDir, "track_" + Guid.NewGuid().ToString("N"));
                string tempOutTemplate = tempBase + ".%(ext)s";
                string expectedMp3 = tempBase + ".mp3";

                string extractorError = null;
                bool done = false;

                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = ytdlpPath,
                            Arguments = $"-x --audio-format mp3 --no-playlist -o \"{tempOutTemplate}\" \"{inputUrl}\"",
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            CreateNoWindow = true
                        };

                        using (var proc = Process.Start(psi))
                        {
                            string errStr = proc.StandardError.ReadToEnd();
                            proc.WaitForExit(45000);

                            if (!File.Exists(expectedMp3))
                            {
                                extractorError = string.IsNullOrWhiteSpace(errStr)
                                    ? "Failed to convert audio (check ffmpeg.exe next to yt-dlp.exe)"
                                    : errStr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        extractorError = ex.Message;
                    }
                    finally { done = true; }
                });

                while (!done)
                    yield return null;

                if (!File.Exists(expectedMp3))
                {
                    AddSystemMessage($"Stream error: {extractorError}");
                    yield break;
                }

                targetUrl = new Uri(expectedMp3).AbsoluteUri;
                isLocalTempFile = true;
            }

            AddSystemMessage("Buffering audio...");
            AudioType audioType = isLocalTempFile ? AudioType.MPEG : GuessAudioType(targetUrl);

            UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(targetUrl, audioType);
            _activeAudioReq = req;

            try
            {
                if (!isLocalTempFile)
                {
                    req.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                    req.SetRequestHeader("Accept", "audio/mpeg,audio/ogg,audio/*;q=0.9,*/*;q=0.8");
                    try
                    {
                        var uri = new Uri(targetUrl);
                        req.SetRequestHeader("Referer", $"{uri.Scheme}://{uri.Host}/");
                    }
                    catch { }
                }

                var handler = req.downloadHandler.TryCast<DownloadHandlerAudioClip>();
                if (handler != null) handler.streamAudio = true;

                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    if (handler != null && req.downloadedBytes > 65536 && !_audioSource.isPlaying)
                    {
                        AudioClip partialClip = handler.audioClip;
                        if (partialClip != null && partialClip.loadState == AudioDataLoadState.Loaded)
                        {
                            _audioSource.clip = partialClip;
                            _audioSource.Play();
                            AddSystemMessage("Playing audio stream...");
                        }
                    }

                    yield return null;
                }

                if (req.result != UnityWebRequest.Result.Success)
                {
                    string err = !string.IsNullOrEmpty(req.error) ? req.error : $"HTTP {req.responseCode}";
                    AddSystemMessage($"Audio download failed: {err}");
                    yield break;
                }

                string contentType = isLocalTempFile ? "audio/mpeg" : (req.GetResponseHeader("Content-Type") ?? "");
                if (contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AddSystemMessage("Link returned an HTML page instead of an audio stream.");
                    yield break;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(req);
                if (clip == null || clip.loadState == AudioDataLoadState.Failed)
                {
                    AddSystemMessage($"Failed to decode audio (Content-Type: {contentType})");
                    yield break;
                }

                if (!_audioSource.isPlaying)
                {
                    _audioSource.clip = clip;
                    _audioSource.Play();
                    AddSystemMessage("Playing audio!");
                }
            }
            finally
            {
                if (_activeAudioReq == req) _activeAudioReq = null;
                req?.Dispose();
            }
        }

        private bool IsExtractorPageUrl(string url)
        {
            string lower = url.ToLowerInvariant();
            return lower.Contains("youtube.com") || lower.Contains("youtu.be/") || lower.Contains("soundcloud.com");
        }

        private AudioType GuessAudioType(string url)
        {
            string lower = url.ToLowerInvariant();
            if (lower.Contains(".ogg") || lower.Contains("mime=audio%2fogg"))
                return AudioType.OGGVORBIS;
            if (lower.Contains(".wav"))
                return AudioType.WAV;
            return AudioType.MPEG;
        }

        private void OpenChat()
        {
            _prevCursorVisible = Cursor.visible;
            _prevCursorLockState = Cursor.lockState;

            UpdateAutoScaleFontSize();
            ClampWindowToScreen();
            IsChatOpen = true;
            _restoreInputPending = false;
            _restoreDelayFrames = 0;

            _caretPos = _input.Length;
            _selAnchor = -1;
            ClearHistorySelection();

            _scrollOffset = 0;
            _skipFirstFrame = true;
            _fallVelocity = 0f;
            _isDraggingInputSel = false;
            _isDraggingHistSel = false;
            _isDraggingWindow = false;
            _isResizingWindow = false;

            DisableAllGameActionMaps();

            if (_prevCursorLockState == CursorLockMode.Locked)
            {
                SetPlayerControl(false);
                _didDisablePlayerControl = true;
            }
            else
                _didDisablePlayerControl = false;

            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        private void CloseChat()
        {
            if (_isDraggingWindow || _isResizingWindow)
                SaveSettings();

            IsChatOpen = false;
            _restoreInputPending = true;
            _restoreDelayFrames = 2;

            _selAnchor = -1;
            ClearHistorySelection();
            _scrollOffset = 0;
            _heldKeyControl = null;
            _heldIsSpace = false;

            if (_didDisablePlayerControl)
            {
                SetPlayerControl(true);
                _didDisablePlayerControl = false;
            }

            Cursor.lockState = _prevCursorLockState;
            Cursor.visible = _prevCursorVisible;
        }

        private void SetPlayerControl(bool enabled)
        {
            try
            {
                if (_cachedController == null || !_cachedController.gameObject.activeInHierarchy)
                {
                    if (Camera.main != null)
                        _cachedController = Camera.main.GetComponentInParent<PlayerController>();
                    if (_cachedController == null)
                    {
                        GameObject playerObj = GameObject.FindWithTag("Player");
                        if (playerObj != null)
                            _cachedController = playerObj.GetComponent<PlayerController>();
                    }
                }
                if (_cachedController != null)
                    _cachedController.EnableController(enabled, true, false);
            }
            catch { }
        }

        private void SendNetworkMessage(string text)
        {
            string sender = !string.IsNullOrEmpty(PhotonNetwork.NickName)
                ? PhotonNetwork.NickName
                : "Player";
            AddMessage(sender, text);

            try
            {
                if (PhotonNetwork.InRoom)
                {
                    string packet = $"{sender}\n{text}";
                    var options = new RaiseEventOptions { Receivers = ReceiverGroup.Others };
                    PhotonNetwork.RaiseEvent(ChatEventCode, (Il2CppSystem.String)packet, options, SendOptions.SendReliable);
                }
            }
            catch (Exception ex)
            {
                ChatPlugin.Instance.Log.LogError($"[SSCoopChatMod] Send failed: {ex}");
            }
        }


        // Network messages solo test
        // private void SendNetworkMessage(string text)
        // {
        //     string sender = !string.IsNullOrEmpty(PhotonNetwork.NickName)
        //         ? PhotonNetwork.NickName
        //         : "Player";

        //     // AddMessage(sender, text);

        //     try
        //     {
        //         if (PhotonNetwork.InRoom)
        //         {
        //             string packet = $"{sender}\n{text}";
        //             var options = new RaiseEventOptions { Receivers = ReceiverGroup.All };
        //             PhotonNetwork.RaiseEvent(ChatEventCode, (Il2CppSystem.String)packet, options, SendOptions.SendReliable);
        //         }
        //         else
        //         {
        //             AddSystemMessage("Not in Photon room (local test)");
        //         }
        //     }
        //     catch (Exception ex)
        //     {
        //         ChatPlugin.Instance.Log.LogError($"[ChatMod] Send failed: {ex}");
        //     }
        // }

        private void OnPhotonEvent(EventData photonEvent)
        {
            if (photonEvent == null)
                return;

            if (photonEvent.Code == ChatEventCode)
            {
                string packet = photonEvent.CustomData?.ToString();
                if (!string.IsNullOrEmpty(packet))
                {
                    int sep = packet.IndexOf('\n');
                    if (sep > 0)
                        AddMessage(packet.Substring(0, sep), packet.Substring(sep + 1));
                }
            }
            else if (photonEvent.Code == AudioEventCode)
            {
                string packet = photonEvent.CustomData?.ToString();
                if (!string.IsNullOrEmpty(packet))
                {
                    string[] lines = packet.Split(new[] { '\n' }, 3);
                    if (lines.Length == 3)
                    {
                        string sender = lines[0];
                        string action = lines[1];
                        string url = lines[2];

                        if (action == "PLAY")
                            AddSystemMessage($"{sender} started audio link");
                        else if (action == "STOP")
                            AddSystemMessage($"{sender} stopped audio");

                        HandleAudioAction(action, url);
                    }
                }
            }
        }

        public void AddMessage(string sender, string text)
        {
            string time = DateTime.Now.ToString("HH:mm");
            _messages.Add(new ChatEntry { FullText = $"[{time}] {sender}: {text}" });
            if (_messages.Count > 120)
                _messages.RemoveAt(0);
            _scrollOffset = 0;
            _lastMessageTime = Time.time;
        }

        public void AddSystemMessage(string text)
        {
            _messages.Add(new ChatEntry { FullText = $"* {text}" });
            if (_messages.Count > 120)
                _messages.RemoveAt(0);
            _scrollOffset = 0;
            _lastMessageTime = Time.time;
        }

        private void ShowToast(string msg)
        {
            _copyToast = msg;
            _copyToastTime = Time.time;
        }

        private void EnsureTexture()
        {
            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(1, 1);
                _whiteTex.SetPixel(0, 0, Color.white);
                _whiteTex.Apply();
            }
        }

        private void DrawRectColor(Rect rect, Color color)
        {
            EnsureTexture();
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _whiteTex);
            GUI.color = prev;
        }

        private float MeasureTextWidth(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 0f;

            if (_tempContent == null)
                _tempContent = new GUIContent();

            _tempContent.text = text;
            try
            {
                return GUI.skin.label.CalcSize(_tempContent).x;
            }
            catch
            {
                return text.Length * (_fontSize * 0.55f);
            }
        }

        private int GetCharIndexAtX(string text, float localX)
        {
            if (string.IsNullOrEmpty(text) || localX <= 0f)
                return 0;

            float prevW = 0f;
            for (int i = 1; i <= text.Length; i++)
            {
                float w = MeasureTextWidth(text.Substring(0, i));

                if (localX < (prevW + w) * 0.5f)
                    return i - 1;

                prevW = w;
            }
            return text.Length;
        }

        private void RebuildWrappedLines(float maxTextWidth)
        {
            _lastRenderedLines.Clear();
            if (maxTextWidth < 60f) maxTextWidth = 60f;

            for (int eIdx = 0; eIdx < _messages.Count; eIdx++)
            {
                string full = _messages[eIdx].FullText;
                if (string.IsNullOrEmpty(full))
                    continue;

                int pos = 0;
                bool first = true;
                while (pos < full.Length)
                {
                    int remaining = full.Length - pos;
                    if (MeasureTextWidth(full.Substring(pos, remaining)) <= maxTextWidth)
                    {
                        _lastRenderedLines.Add(new VisualLine
                        {
                            EntryIndex = eIdx,
                            LineText = full.Substring(pos, remaining),
                            IsFirstLineOfEntry = first
                        });
                        break;
                    }

                    int fitLen = 1;
                    int lastSpace = -1;
                    for (int len = 1; len <= remaining; len++)
                    {
                        if (full[pos + len - 1] == ' ') lastSpace = len;
                        if (MeasureTextWidth(full.Substring(pos, len)) > maxTextWidth)
                        {
                            fitLen = Math.Max(1, len - 1);
                            break;
                        }
                        fitLen = len;
                    }

                    if (lastSpace > fitLen / 3)
                        fitLen = lastSpace;

                    string chunk = full.Substring(pos, fitLen).TrimEnd();
                    if (chunk.Length == 0)
                        chunk = full.Substring(pos, fitLen);

                    _lastRenderedLines.Add(new VisualLine
                    {
                        EntryIndex = eIdx,
                        LineText = chunk,
                        IsFirstLineOfEntry = first
                    });

                    pos += fitLen;
                    while (pos < full.Length && full[pos] == ' ')
                        pos++;
                    first = false;
                }
            }
        }

        private int GetVisibleLineCapacity()
        {
            float lineHeight = GetLineHeight();
            float headerHeight = IsChatOpen ? 24f : 0f;
            float emojiBarHeight = IsChatOpen ? (lineHeight + 6f) : 0f;
            float inputBoxHeight = IsChatOpen ? (lineHeight + 10f) : 0f;
            float bottomArea = IsChatOpen ? (emojiBarHeight + inputBoxHeight + 16f) : 12f;
            float available = _windowRect.height - headerHeight - bottomArea - 10f;

            return Math.Max(1, Mathf.FloorToInt(available / lineHeight));
        }

        private void OnGUI()
        {
            if (ShouldBlockExternalKeyboard && Event.current != null && Event.current.isKey)
            {
                if (Event.current.keyCode == KeyCode.Escape ||
                    Event.current.keyCode == KeyCode.Return ||
                    Event.current.keyCode == KeyCode.KeypadEnter)
                {
                    Event.current.Use();
                }
            }

            if (!IsChatOpen && Time.time - _lastMessageTime > 6f)
                return;
            if (!IsChatOpen && _messages.Count == 0)
                return;

            IsReadingForChat = true;
            try
            {
                try
                {
                    GUI.skin.label.fontSize = _fontSize;
                    GUI.skin.label.normal.textColor = TextColor;
                    GUI.skin.label.wordWrap = false;
                }
                catch { }

                float lineHeight = GetLineHeight();
                float padding = 10f;
                float headerHeight = IsChatOpen ? 24f : 0f;
                float copyBtnWidth = lineHeight;

                if (IsChatOpen)
                    HandleWindowDragAndResize();

                DrawRectColor(_windowRect, BgColor);
                DrawRectColor(new Rect(_windowRect.x, _windowRect.y, _windowRect.width, 1f), BorderColor);
                DrawRectColor(new Rect(_windowRect.x, _windowRect.y + _windowRect.height - 1f, _windowRect.width, 1f), BorderColor);
                DrawRectColor(new Rect(_windowRect.x, _windowRect.y, 1f, _windowRect.height), BorderColor);
                DrawRectColor(new Rect(_windowRect.x + _windowRect.width - 1f, _windowRect.y, 1f, _windowRect.height), BorderColor);

                if (IsChatOpen)
                {
                    Rect headerRect = new Rect(_windowRect.x + 1f, _windowRect.y + 1f, _windowRect.width - 2f, headerHeight);
                    DrawRectColor(headerRect, HeaderBgColor);

                    GUI.skin.label.normal.textColor = MutedTextColor;
                    int prevSize = GUI.skin.label.fontSize;
                    GUI.skin.label.fontSize = Math.Max(11, _fontSize - 3);
                    GUI.Label(new Rect(headerRect.x + 8f, headerRect.y + 2f, 240f, headerHeight), $"⋮⋮ Room Chat [{_openChatKey}]");

                    if (_scrollOffset > 0)
                        GUI.Label(new Rect(headerRect.x + headerRect.width - 130f, headerRect.y + 2f, 125f, headerHeight), $"↑ Scroll: {_scrollOffset}");
                    else if (Time.time - _copyToastTime < 2f && !string.IsNullOrEmpty(_copyToast))
                        GUI.Label(new Rect(headerRect.x + headerRect.width - 145f, headerRect.y + 2f, 140f, headerHeight), _copyToast);

                    GUI.skin.label.fontSize = prevSize;
                    GUI.skin.label.normal.textColor = TextColor;
                }

                float availableTextWidth = _windowRect.width - (padding * 2f) - (IsChatOpen ? copyBtnWidth + 8f : 0f);
                RebuildWrappedLines(availableTextWidth);

                int visibleCapacity = GetVisibleLineCapacity();
                int totalLines = _lastRenderedLines.Count;
                _scrollOffset = Mathf.Clamp(_scrollOffset, 0, Math.Max(0, totalLines - visibleCapacity));

                int endIndex = Math.Max(0, totalLines - _scrollOffset);
                int startIndex = Math.Max(0, endIndex - visibleCapacity);
                float currentY = _windowRect.y + headerHeight + 6f;

                for (int i = startIndex; i < endIndex; i++)
                {
                    VisualLine vLine = _lastRenderedLines[i];
                    Rect lineRect = new Rect(_windowRect.x + padding, currentY, availableTextWidth, lineHeight);

                    if (IsChatOpen)
                    {
                        if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && lineRect.Contains(Event.current.mousePosition))
                        {
                            _selAnchor = -1;
                            int charIdx = GetCharIndexAtX(vLine.LineText, Event.current.mousePosition.x - lineRect.x);
                            _histSelLine = i;
                            _histSelAnchorChar = charIdx;
                            _histSelCaretChar = charIdx;
                            _isDraggingHistSel = true;
                            Event.current.Use();
                        }
                        else if (_isDraggingHistSel && _histSelLine == i && Event.current.type == EventType.MouseDrag)
                        {
                            _histSelCaretChar = GetCharIndexAtX(vLine.LineText, Event.current.mousePosition.x - lineRect.x);
                            Event.current.Use();
                        }
                        else if (_isDraggingHistSel && Event.current.type == EventType.MouseUp)
                        {
                            _isDraggingHistSel = false;
                            if (_histSelAnchorChar == _histSelCaretChar)
                                ClearHistorySelection();
                        }

                        if (_histSelLine == i && HasHistorySelection())
                        {
                            int s = Mathf.Clamp(Math.Min(_histSelAnchorChar, _histSelCaretChar), 0, vLine.LineText.Length);
                            int e = Mathf.Clamp(Math.Max(_histSelAnchorChar, _histSelCaretChar), 0, vLine.LineText.Length);
                            float selX = lineRect.x + MeasureTextWidth(vLine.LineText.Substring(0, s));
                            float selW = MeasureTextWidth(vLine.LineText.Substring(s, e - s));
                            DrawRectColor(new Rect(selX, currentY + 1f, selW, lineHeight - 2f), SelectionColor);
                        }
                    }

                    GUI.Label(lineRect, vLine.LineText);

                    if (IsChatOpen && vLine.IsFirstLineOfEntry)
                    {
                        Rect copyBtnRect = new Rect(_windowRect.x + _windowRect.width - padding - copyBtnWidth, currentY + 1f, copyBtnWidth, lineHeight - 2f);
                        bool hover = copyBtnRect.Contains(Event.current.mousePosition);
                        DrawRectColor(copyBtnRect, hover ? BtnHoverColor : BtnColor);
                        GUI.Label(new Rect(copyBtnRect.x + (copyBtnWidth * 0.22f), copyBtnRect.y, copyBtnWidth, lineHeight), "❐");

                        if (hover && Event.current.type == EventType.MouseDown && Event.current.button == 0)
                        {
                            SetClipboardText(_messages[vLine.EntryIndex].FullText);
                            ShowToast("Message copied");
                            Event.current.Use();
                        }
                    }

                    currentY += lineHeight;
                }

                if (IsChatOpen)
                {
                    float emojiBarHeight = lineHeight + 6f;
                    float inputBoxHeight = lineHeight + 10f;

                    float emojiY = _windowRect.y + _windowRect.height - padding - inputBoxHeight - emojiBarHeight - 4f;
                    float emojiX = _windowRect.x + padding;
                    float emojiBtnW = lineHeight + 6f;

                    foreach (string sym in QuickSymbols)
                    {
                        if (emojiX + emojiBtnW > _windowRect.x + _windowRect.width - 28f)
                            break;

                        Rect eRect = new Rect(emojiX, emojiY, emojiBtnW, emojiBarHeight - 2f);
                        bool eHover = eRect.Contains(Event.current.mousePosition);
                        DrawRectColor(eRect, eHover ? BtnHoverColor : BtnColor);
                        GUI.Label(new Rect(eRect.x + (emojiBtnW * 0.25f), eRect.y + 1f, emojiBtnW, emojiBarHeight), sym);

                        if (eHover && Event.current.type == EventType.MouseDown && Event.current.button == 0)
                        {
                            InsertTextAtCaret(sym);
                            Event.current.Use();
                        }
                        emojiX += emojiBtnW + 4f;
                    }

                    float inputY = _windowRect.y + _windowRect.height - padding - inputBoxHeight;
                    Rect inputRect = new Rect(_windowRect.x + padding, inputY, _windowRect.width - (padding * 2f) - 14f, inputBoxHeight);
                    DrawRectColor(inputRect, InputBgColor);
                    DrawRectColor(new Rect(inputRect.x, inputRect.y, inputRect.width, 1f), BorderColor);

                    string prefix = "> ";
                    float textStartX = inputRect.x + 8f;
                    float contentStartX = textStartX + MeasureTextWidth(prefix);

                    if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && inputRect.Contains(Event.current.mousePosition))
                    {
                        ClearHistorySelection();
                        float localClickX = Event.current.mousePosition.x - contentStartX;
                        int clickedIdx = GetCharIndexAtX(_input, localClickX);
                        if (Keyboard.current != null && IsShiftPressed(Keyboard.current))
                        {
                            if (_selAnchor == -1) _selAnchor = _caretPos;
                        }
                        else
                        {
                            _selAnchor = clickedIdx;
                        }
                        _caretPos = clickedIdx;
                        _isDraggingInputSel = true;
                        Event.current.Use();
                    }
                    else if (_isDraggingInputSel && Event.current.type == EventType.MouseDrag)
                    {
                        float localDragX = Event.current.mousePosition.x - contentStartX;
                        _caretPos = GetCharIndexAtX(_input, localDragX);
                        Event.current.Use();
                    }
                    else if (_isDraggingInputSel && Event.current.type == EventType.MouseUp)
                    {
                        _isDraggingInputSel = false;
                        if (_selAnchor == _caretPos) _selAnchor = -1;
                        Event.current.Use();
                    }

                    if (HasInputSelection())
                    {
                        GetInputSelectionRange(out int start, out int end);
                        float selX = contentStartX + MeasureTextWidth(_input.Substring(0, start));
                        float selW = MeasureTextWidth(_input.Substring(start, end - start));
                        DrawRectColor(new Rect(selX, inputRect.y + 3f, selW, lineHeight - 2f), SelectionColor);
                    }

                    GUI.Label(new Rect(textStartX, inputRect.y + 3f, inputRect.width - 16f, lineHeight), prefix + _input);

                    if (Mathf.FloorToInt(Time.unscaledTime * 2f) % 2 == 0)
                    {
                        float caretX = contentStartX + MeasureTextWidth(_input.Substring(0, _caretPos));
                        DrawRectColor(new Rect(caretX, inputRect.y + 4f, 1.5f, lineHeight - 4f), TextColor);
                    }

                    Rect resizeGrip = new Rect(_windowRect.x + _windowRect.width - 16f, _windowRect.y + _windowRect.height - 16f, 16f, 16f);
                    bool gripHover = resizeGrip.Contains(Event.current.mousePosition);
                    DrawRectColor(new Rect(resizeGrip.x + 4f, resizeGrip.y + 4f, 10f, 10f), gripHover || _isResizingWindow ? BtnHoverColor : BorderColor);
                }
            }
            finally
            {
                IsReadingForChat = false;
            }
        }

        private void HandleWindowDragAndResize()
        {
            Vector2 mousePos = Event.current.mousePosition;
            Rect headerRect = new Rect(_windowRect.x, _windowRect.y, _windowRect.width, 24f);
            Rect resizeGrip = new Rect(_windowRect.x + _windowRect.width - 18f, _windowRect.y + _windowRect.height - 18f, 18f, 18f);

            if (Event.current.type == EventType.MouseDown && Event.current.button == 0)
            {
                if (resizeGrip.Contains(mousePos))
                {
                    _isResizingWindow = true;
                    _resizeStartMouse = mousePos;
                    _resizeStartRect = _windowRect;
                    Event.current.Use();
                }
                else if (headerRect.Contains(mousePos))
                {
                    _isDraggingWindow = true;
                    _dragOffset = mousePos - new Vector2(_windowRect.x, _windowRect.y);
                    Event.current.Use();
                }
            }
            else if (Event.current.type == EventType.MouseDrag)
            {
                if (_isResizingWindow)
                {
                    Vector2 d = mousePos - _resizeStartMouse;
                    _windowRect.width = _resizeStartRect.width + d.x;
                    _windowRect.height = _resizeStartRect.height + d.y;
                    ClampWindowToScreen();
                    Event.current.Use();
                }
                else if (_isDraggingWindow)
                {
                    _windowRect.x = mousePos.x - _dragOffset.x;
                    _windowRect.y = mousePos.y - _dragOffset.y;
                    ClampWindowToScreen();
                    Event.current.Use();
                }
            }
            else if (Event.current.type == EventType.MouseUp &&
                    (_isResizingWindow || _isDraggingWindow))
            {
                _isResizingWindow = false;
                _isDraggingWindow = false;
                SaveSettings();
                Event.current.Use();
            }
        }

        private void SetClipboardText(string text)
        {
            try
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    EmptyClipboard();
                    byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
                    IntPtr hGlobal = GlobalAlloc(0x0042, (UIntPtr)bytes.Length);
                    if (hGlobal != IntPtr.Zero)
                    {
                        IntPtr target = GlobalLock(hGlobal);
                        if (target != IntPtr.Zero)
                        {
                            Marshal.Copy(bytes, 0, target, bytes.Length);
                            GlobalUnlock(hGlobal);
                            SetClipboardData(CF_UNICODETEXT, hGlobal);
                        }
                    }
                    CloseClipboard();

                    return;
                }
            }
            catch { }

            try
            {
                GUIUtility.systemCopyBuffer = text;
            }
            catch { }
        }

        private string GetClipboardText()
        {
            try
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    IntPtr handle = GetClipboardData(CF_UNICODETEXT);
                    if (handle != IntPtr.Zero)
                    {
                        IntPtr pointer = GlobalLock(handle);
                        if (pointer != IntPtr.Zero)
                        {
                            string res = Marshal.PtrToStringUni(pointer);
                            GlobalUnlock(handle);
                            CloseClipboard();

                            return res ?? "";
                        }
                    }
                    CloseClipboard();
                }
            }
            catch { }

            try
            {
                return GUIUtility.systemCopyBuffer ?? "";
            }
            catch
            {
                return "";
            }
        }
    }
}
