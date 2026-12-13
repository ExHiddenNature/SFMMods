using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace SFM.WindowResize;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BasePlugin
{
	public class Options
	{
		public bool Console;
		public int? X = null;
		public int? Y = null;
		public int? Width = null;
		public int? Height = null;
		public bool Windowed = false;

		public bool HasMove => X.HasValue || Y.HasValue;
		public bool HasSize => Width.HasValue || Height.HasValue;
		public bool HasCustomSettings => Windowed || HasMove || HasSize;

		public Options(bool console)
		{
			Console = console;

			X = CommandLine.GetArg(Console ? "-cx" : "-x", int.Parse);
			Y = CommandLine.GetArg(Console ? "-cy" : "-y", int.Parse);
			Width = CommandLine.GetArg(Console ? "-cw" : "-w", int.Parse);
			Height = CommandLine.GetArg(Console ? "-ch" : "-h", int.Parse);
			Windowed = !Console && (CommandLine.HasArg("-windowed") || HasMove || HasSize);
		}
	}

	public static new ManualLogSource Log = null!;
	public static Options UnityWindowOptions = null!;
	public static Options ConsoleWindowOptions = null!;

	public override void Load()
	{
		Log = base.Log;
		UnityWindowOptions = new Options(false);
		ConsoleWindowOptions = new Options(true);

		ClassInjector.RegisterTypeInIl2Cpp<WindowResizeController>();
		AddComponent<WindowResizeController>();

		var harmony = new Harmony("SFM.WindowResize");
		harmony.PatchAll();

		Log.LogInfo($"[SFM.WindowResize] Loaded. Unity: [Windowed={UnityWindowOptions.Windowed}, W={UnityWindowOptions.Width}, H={UnityWindowOptions.Height}, X={UnityWindowOptions.X}, Y={UnityWindowOptions.Y}], Console: [W={ConsoleWindowOptions.Width}, H={ConsoleWindowOptions.Height}, X={ConsoleWindowOptions.X}, Y={ConsoleWindowOptions.Y}]");
	}
}

public class WindowResizeController : MonoBehaviour
{
	public WindowResizeController(IntPtr ptr) : base(ptr) { }

	private static bool _deferredApplyPending = false;
	private static int _settleFrames = 0;
	private static int _waitTimeoutFrames = 0;
	private static bool _initialLaunchApplied = false;

	public static void ScheduleDeferredApply()
	{
		_deferredApplyPending = true;
		_settleFrames = 3; // Wait 3 stable frames after windowed mode is confirmed
		_waitTimeoutFrames = 180; // Timeout after ~3 seconds if never becomes windowed
		Plugin.Log.LogInfo("[SFM.WindowResize] Scheduled deferred style & position apply.");
	}

	private void Start()
	{
		if (Plugin.UnityWindowOptions.HasCustomSettings || Plugin.ConsoleWindowOptions.HasCustomSettings)
		{
			ScheduleDeferredApply();
		}
	}

	private void Update()
	{
		var unityHwnd = WindowHelper.GetUnityWindow();

		// 1. Handle deferred window positioning / initial placement
		if (_deferredApplyPending)
		{
			_waitTimeoutFrames--;
			if (_waitTimeoutFrames <= 0)
			{
				Plugin.Log.LogWarning("[SFM.WindowResize] Deferred apply timed out waiting for windowed mode.");
				_deferredApplyPending = false;
			}
			else if (!Screen.fullScreen && Screen.fullScreenMode == FullScreenMode.Windowed)
			{
				if (_settleFrames > 0)
				{
					_settleFrames--;
				}
				else
				{
					_deferredApplyPending = false;
					var isInitial = !_initialLaunchApplied;
					_initialLaunchApplied = true;

					if (unityHwnd != IntPtr.Zero)
					{
						Plugin.Log.LogInfo($"[SFM.WindowResize] Executing deferred apply for Unity window (isInitial={isInitial}).");
						WindowHelper.ApplyStyleToWindow(unityHwnd, isConsole: false, applyPosAndSize: isInitial);
					}

					if (isInitial)
					{
						var consoleHwnd = WindowHelper.GetConsoleWindow();
						if (consoleHwnd != IntPtr.Zero && Plugin.ConsoleWindowOptions.HasCustomSettings)
						{
							Plugin.Log.LogInfo("[SFM.WindowResize] Executing deferred apply for Console window.");
							WindowHelper.ApplyStyleToWindow(consoleHwnd, isConsole: true, applyPosAndSize: true);
						}
					}
				}
			}
		}

		// 2. Persist the Style: ensure WS_THICKFRAME and WS_MAXIMIZEBOX remain set when windowed
		if (!_deferredApplyPending && !Screen.fullScreen && Screen.fullScreenMode == FullScreenMode.Windowed && unityHwnd != IntPtr.Zero)
		{
			WindowHelper.EnsureResizableStyle(unityHwnd);
		}
	}
}

[HarmonyPatch(typeof(WindowModeOptionApplyer), nameof(WindowModeOptionApplyer.Apply))]
public static class WindowModeOptionApplyer_Apply_Patch
{
	private static bool _firstApply = true;

	[HarmonyPrefix]
	public static bool Prefix()
	{
		try
		{
			var options = Plugin.UnityWindowOptions;

			if (_firstApply && options.HasCustomSettings)
			{
				WindowModeOptionApplyer.InitializeIfNeed();
				var opt = GameState.OptionData;
				if (opt != null)
				{
					Plugin.Log.LogInfo("[SFM.WindowResize] Overriding OptionData.WindowMode = 0 (Windowed) on game launch.");
					opt.WindowMode = 0;
				}

				if (options.HasSize)
				{
					_firstApply = false;

					var (defaultW, defaultH) = GetDefaultResolution();
					var targetW = options.Width ?? defaultW;
					var targetH = options.Height ?? defaultH;

					var maxFps = (opt != null && opt.MaxFrameRate >= 0) ? (uint)opt.MaxFrameRate : 0u;
					var refreshRate = new RefreshRate { numerator = maxFps, denominator = 1 };

					Plugin.Log.LogInfo($"[SFM.WindowResize] Intercepted Apply(): calling Screen.SetResolution({targetW}, {targetH}, FullScreenMode.Windowed, {maxFps}fps)");
					Screen.fullScreen = false;
					Screen.SetResolution(targetW, targetH, FullScreenMode.Windowed, refreshRate);

					WindowResizeController.ScheduleDeferredApply();
					return false; // Skip original Apply() since we handled resolution
				}
			}
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[SFM.WindowResize] Error in WindowModeOptionApplyer.Apply Prefix: {ex}");
		}

		return true; // Let original Apply() run
	}

	[HarmonyPostfix]
	public static void Postfix()
	{
		try
		{
			_firstApply = false;
			var opt = GameState.OptionData;
			var isWindowed = (opt != null && opt.WindowMode == 0) || Plugin.UnityWindowOptions.Windowed || Plugin.UnityWindowOptions.HasCustomSettings;

			if (isWindowed)
			{
				Plugin.Log.LogInfo("[SFM.WindowResize] Windowed mode active or requested. Scheduling deferred apply.");
				WindowResizeController.ScheduleDeferredApply();
			}
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[SFM.WindowResize] Error in WindowModeOptionApplyer.Apply Postfix: {ex}");
		}
	}

	private static (int width, int height) GetDefaultResolution()
	{
		var opt = GameState.OptionData;
		if (opt != null)
		{
			try
			{
				var list = opt.AspectRatioIndex != 0 ? WindowModeOptionApplyer.WideResolutionDataList : WindowModeOptionApplyer.ResolutionDataList;
				if (list != null && opt.Resolusion >= 0 && opt.Resolusion < list.Count)
				{
					var res = list[opt.Resolusion];
					return (res.X, res.Y);
				}
			}
			catch (Exception ex)
			{
				Plugin.Log.LogWarning($"[SFM.WindowResize] Failed to read default resolution: {ex.Message}");
			}
		}
		return (Screen.width > 0 ? Screen.width : 1920, Screen.height > 0 ? Screen.height : 1080);
	}
}

public static class WindowHelper
{
	private const int GWL_STYLE = -16;
	private const int GWL_EXSTYLE = -20;
	private const int GW_OWNER = 4;

	private const uint WS_THICKFRAME = 0x00040000;
	private const uint WS_MAXIMIZEBOX = 0x00010000;

	private const uint SWP_NOSIZE = 0x0001;
	private const uint SWP_NOMOVE = 0x0002;
	private const uint SWP_NOZORDER = 0x0004;
	private const uint SWP_FRAMECHANGED = 0x0020;

	[StructLayout(LayoutKind.Sequential)]
	public struct RECT
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

	[DllImport("kernel32.dll")]
	public static extern IntPtr GetConsoleWindow();

	[DllImport("kernel32.dll")]
	private static extern uint GetCurrentProcessId();

	[DllImport("user32.dll")]
	private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
	private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
	private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

	[DllImport("user32.dll")]
	private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

	[DllImport("user32.dll")]
	private static extern bool IsWindowVisible(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern bool IsWindow(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

	[DllImport("user32.dll")]
	private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

	[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
	private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

	[DllImport("user32.dll")]
	private static extern bool AdjustWindowRectEx(ref RECT lpRect, uint dwStyle, bool bMenu, uint dwExStyle);

	private static IntPtr _cachedUnityHwnd = IntPtr.Zero;

	public static IntPtr GetUnityWindow()
	{
		if (_cachedUnityHwnd != IntPtr.Zero && IsWindow(_cachedUnityHwnd))
			return _cachedUnityHwnd;

		var currentPid = GetCurrentProcessId();
		var consoleHandle = GetConsoleWindow();
		var windowHandle = IntPtr.Zero;
		var classNameBuffer = new StringBuilder(64);

		EnumWindows((hWnd, lParam) =>
		{
			GetWindowThreadProcessId(hWnd, out var pid);
			if (
				pid != currentPid ||
				hWnd == consoleHandle ||
				!IsWindowVisible(hWnd) ||
				GetWindow(hWnd, GW_OWNER) != IntPtr.Zero
			)
			{
				return true;
			}

			classNameBuffer.Clear();
			GetClassName(hWnd, classNameBuffer, classNameBuffer.Capacity);

			if (string.Equals(classNameBuffer.ToString(), "UnityWndClass", StringComparison.Ordinal))
			{
				windowHandle = hWnd;
				return false;
			}
			return true;
		}, IntPtr.Zero);

		_cachedUnityHwnd = windowHandle;
		return windowHandle;
	}

	public static void EnsureResizableStyle(IntPtr hWnd)
	{
		if (hWnd == IntPtr.Zero)
			return;

		var currentStyle = (uint)(GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64() & 0xFFFFFFFF);
		var desiredStyle = currentStyle | WS_THICKFRAME | WS_MAXIMIZEBOX;
		if (currentStyle != desiredStyle)
		{
			SetWindowLongPtr(hWnd, GWL_STYLE, new IntPtr((long)desiredStyle));
			SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
			Plugin.Log.LogInfo("[SFM.WindowResize] Re-asserted WS_THICKFRAME | WS_MAXIMIZEBOX on Unity window.");
		}
	}

	public static void ApplyStyleToWindow(IntPtr hWnd, bool isConsole, bool applyPosAndSize)
	{
		if (hWnd == IntPtr.Zero)
			return;

		var currentStyle = (uint)(GetWindowLongPtr(hWnd, GWL_STYLE).ToInt64() & 0xFFFFFFFF);
		var currentExStyle = (uint)(GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64() & 0xFFFFFFFF);
		var newStyle = currentStyle | WS_THICKFRAME | WS_MAXIMIZEBOX;
		if (newStyle != currentStyle)
		{
			SetWindowLongPtr(hWnd, GWL_STYLE, new IntPtr((long)newStyle));
		}

		var flags = SWP_NOZORDER | SWP_FRAMECHANGED;
		if (!applyPosAndSize)
		{
			SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0, flags | SWP_NOMOVE | SWP_NOSIZE);
			return;
		}

		var options = isConsole ? Plugin.ConsoleWindowOptions : Plugin.UnityWindowOptions;
		var hasMove = options.HasMove;
		var hasSize = options.HasSize;
		Plugin.Log.LogInfo($"[SFM.WindowResize] Applying layout to {(isConsole ? "Console" : "Game")}: X={options.X}, Y={options.Y}, W={options.Width}, H={options.Height}");

		if (!hasMove && !hasSize)
		{
			SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0, flags | SWP_NOMOVE | SWP_NOSIZE);
			return;
		}

		if (!GetWindowRect(hWnd, out var winRect) || !GetClientRect(hWnd, out var clientRect))
		{
			Plugin.Log.LogWarning($"[SFM.WindowResize] Failed to query rects for HWND: {hWnd}. Applying frame style only.");
			SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0, flags | SWP_NOMOVE | SWP_NOSIZE);
			return;
		}

		var targetX = options.X ?? winRect.Left;
		var targetY = options.Y ?? winRect.Top;

		// Base target dimensions on client rect to avoid compounding frame borders
		var targetClientW = options.Width ?? (clientRect.Right - clientRect.Left);
		var targetClientH = options.Height ?? (clientRect.Bottom - clientRect.Top);

		var calcRect = new RECT
		{
			Left = 0,
			Top = 0,
			Right = targetClientW,
			Bottom = targetClientH
		};
		AdjustWindowRectEx(ref calcRect, newStyle, false, currentExStyle);

		var targetW = calcRect.Right - calcRect.Left;
		var targetH = calcRect.Bottom - calcRect.Top;

		if (!hasMove)
			flags |= SWP_NOMOVE;
		if (!hasSize)
			flags |= SWP_NOSIZE;

		Plugin.Log.LogInfo($"[SFM.WindowResize] SetWindowPos HWND: {hWnd}, X={targetX}, Y={targetY}, W={targetW}, H={targetH} (Client: {targetClientW}x{targetClientH})");
		SetWindowPos(hWnd, IntPtr.Zero, targetX, targetY, targetW, targetH, flags);
	}
}
