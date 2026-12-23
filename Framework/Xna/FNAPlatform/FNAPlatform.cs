#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

#region Using Statements
using System;
using System.IO;
using System.Collections.Generic;

using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;
#endregion

namespace Microsoft.Xna.Framework
{
	internal static class FNAPlatform
	{
		#region Static Constructor

		static FNAPlatform()
		{
			/* I suspect you may have an urge to put an #if in here for new
			 * FNAPlatform implementations.
			 *
			 * DON'T.
			 *
			 * Determine this at runtime, or load dynamically.
			 * No amount of whining will get me to budge on this.
			 * -flibit
			 */

			SetEnv = SDL3_FNAPlatform.SetEnv;

			// Built-in command line arguments
			LaunchParameters args = new LaunchParameters();
			string arg;
			if (args.TryGetValue("enablehighdpi", out arg) && arg == "1")
			{
				Environment.SetEnvironmentVariable(
					"FNA_GRAPHICS_ENABLE_HIGHDPI",
					"1"
				);
			}
			if (args.TryGetValue("usescancodes", out arg) && arg == "1")
			{
				Environment.SetEnvironmentVariable(
					"FNA_KEYBOARD_USE_SCANCODES",
					"1"
				);
			}
			if (args.TryGetValue("disableglobalmouse", out arg) && arg == "1")
			{
				Environment.SetEnvironmentVariable(
					"FNA_MOUSE_DISABLE_GLOBAL_ACCESS",
					"1"
				);
			}
			if (args.TryGetValue("nukesteaminput", out arg) && arg == "1")
			{
				Environment.SetEnvironmentVariable(
					"FNA_NUKE_STEAM_INPUT",
					"1"
				);
			}

			// Compatibility for old variable names
			Environment.SetEnvironmentVariable(
				"FNA_SDL_FORCE_BASE_PATH",
				Environment.GetEnvironmentVariable("FNA_SDL2_FORCE_BASE_PATH")
			);

			Malloc =			SDL3_FNAPlatform.Malloc;
			Free =				SDL3.SDL.SDL_free;
			CreateWindow =			SDL3_FNAPlatform.CreateWindow;
			DisposeWindow =			SDL3_FNAPlatform.DisposeWindow;
			ApplyWindowChanges =		SDL3_FNAPlatform.ApplyWindowChanges;
			ScaleForWindow =		SDL3_FNAPlatform.ScaleForWindow;
			GetWindowBounds =		SDL3_FNAPlatform.GetWindowBounds;
			GetWindowResizable =		SDL3_FNAPlatform.GetWindowResizable;
			SetWindowResizable =		SDL3_FNAPlatform.SetWindowResizable;
			GetWindowBorderless =		SDL3_FNAPlatform.GetWindowBorderless;
			SetWindowBorderless =		SDL3_FNAPlatform.SetWindowBorderless;
			SetWindowTitle =		SDL3_FNAPlatform.SetWindowTitle;
			IsScreenKeyboardShown =		SDL3_FNAPlatform.IsScreenKeyboardShown;
			RegisterGame =			SDL3_FNAPlatform.RegisterGame;
			UnregisterGame =		SDL3_FNAPlatform.UnregisterGame;
			PollEvents =			SDL3_FNAPlatform.PollEvents;
			GetGraphicsAdapters =		SDL3_FNAPlatform.GetGraphicsAdapters;
			GetCurrentDisplayMode =		SDL3_FNAPlatform.GetCurrentDisplayMode;
			GetMonitorHandle =		SDL3_FNAPlatform.GetMonitorHandle;
			GetKeyFromScancode =		SDL3_FNAPlatform.GetKeyFromScancode;
			GetKeyName =			SDL3_FNAPlatform.GetKeyName;
			GetGamePadStyle =		SDL3_FNAPlatform.GetGamePadStyle;
			IsTextInputActive =		SDL3_FNAPlatform.IsTextInputActive;
			StartTextInput =		SDL3_FNAPlatform.StartTextInput;
			StopTextInput =			SDL3_FNAPlatform.StopTextInput;
			SetTextInputRectangle =		SDL3_FNAPlatform.SetTextInputRectangle;
			GetMouseState =			SDL3_FNAPlatform.GetMouseState;
			SetMousePosition =		SDL3_FNAPlatform.WarpMouseInWindow;
			OnIsMouseVisibleChanged =	SDL3_FNAPlatform.OnIsMouseVisibleChanged;
			GetRelativeMouseMode =		SDL3_FNAPlatform.GetRelativeMouseMode;
			SetRelativeMouseMode =		SDL3_FNAPlatform.SetRelativeMouseMode;
			GetGamePadCapabilities =	SDL3_FNAPlatform.GetGamePadCapabilities;
			GetGamePadState =		SDL3_FNAPlatform.GetGamePadState;
			SetGamePadVibration =		SDL3_FNAPlatform.SetGamePadVibration;
			SetGamePadTriggerVibration =	SDL3_FNAPlatform.SetGamePadTriggerVibration;
			GetGamePadGUID =		SDL3_FNAPlatform.GetGamePadGUID;
			SetGamePadLightBar =		SDL3_FNAPlatform.SetGamePadLightBar;
			GetGamePadGyro = 		SDL3_FNAPlatform.GetGamePadGyro;
			GetGamePadAccelerometer =	SDL3_FNAPlatform.GetGamePadAccelerometer;
			GetStorageRoot =		SDL3_FNAPlatform.GetStorageRoot;
			GetDriveInfo =			SDL3_FNAPlatform.GetDriveInfo;
			ReadFileToPointer =		SDL3_FNAPlatform.ReadToPointer;
			FreeFilePointer =		SDL3_FNAPlatform.FreeFilePointer;
			ShowRuntimeError =		SDL3_FNAPlatform.ShowRuntimeError;
			GetTouchCapabilities =		SDL3_FNAPlatform.GetTouchCapabilities;
			UpdateTouchPanelState =		SDL3_FNAPlatform.UpdateTouchPanelState;
			GetNumTouchFingers =		SDL3_FNAPlatform.GetNumTouchFingers;
			SupportsOrientationChanges =	SDL3_FNAPlatform.SupportsOrientationChanges;
			NeedsPlatformMainLoop = 	SDL3_FNAPlatform.NeedsPlatformMainLoop;
			RunPlatformMainLoop =		SDL3_FNAPlatform.RunPlatformMainLoop;
			WrapWindow =			SDL3_FNAPlatform.WrapWindow;
			UnwrapWindow =			SDL3_FNAPlatform.UnwrapWindow;

			FNALoggerEXT.Initialize();

			AppDomain.CurrentDomain.ProcessExit += SDL3_FNAPlatform.ProgramExit;
			TitleLocation = SDL3_FNAPlatform.ProgramInit(args);
		}

		#endregion

		#region Public Static Variables

		public static readonly string TitleLocation;

		/* Setup Text Input Control Character Arrays
		 * (Only 7 control keys supported at this time)
		 */
		public static readonly char[] TextInputCharacters = new char[]
		{
			(char) 2,	// Home
			(char) 3,	// End
			(char) 8,	// Backspace
			(char) 9,	// Tab
			(char) 13,	// Enter
			(char) 127,	// Delete
			(char) 22	// Ctrl+V (Paste)
		};
		public static readonly Dictionary<Keys, int> TextInputBindings = new Dictionary<Keys, int>()
		{
			{ Keys.Home,	0 },
			{ Keys.End,	1 },
			{ Keys.Back,	2 },
			{ Keys.Tab,	3 },
			{ Keys.Enter,	4 },
			{ Keys.Delete,	5 }
			// Ctrl+V is special!
		};

		#endregion

		#region Public Static Methods

		/* Technically this should be IntPtr, but oh well... */
		public delegate IntPtr MallocFunc(int size);
		public static readonly MallocFunc Malloc;

		public delegate void FreeFunc(IntPtr ptr);
		public static readonly FreeFunc Free;

		public delegate void SetEnvFunc(string name, string value);
		public static readonly SetEnvFunc SetEnv;

		public delegate GameWindow CreateWindowFunc();
		public static readonly CreateWindowFunc CreateWindow;

		public delegate void DisposeWindowFunc(GameWindow window);
		public static readonly DisposeWindowFunc DisposeWindow;

		public delegate void ApplyWindowChangesFunc(
			IntPtr window,
			int clientWidth,
			int clientHeight,
			bool wantsFullscreen,
			string screenDeviceName,
			ref string resultDeviceName
		);
		public static readonly ApplyWindowChangesFunc ApplyWindowChanges;

		public delegate void ScaleForWindowFunc(IntPtr window, bool invert, ref int w, ref int h);
		public static readonly ScaleForWindowFunc ScaleForWindow;

		public delegate Rectangle GetWindowBoundsFunc(IntPtr window);
		public static readonly GetWindowBoundsFunc GetWindowBounds;

		public delegate bool GetWindowResizableFunc(IntPtr window);
		public static readonly GetWindowResizableFunc GetWindowResizable;

		public delegate void SetWindowResizableFunc(IntPtr window, bool resizable);
		public static readonly SetWindowResizableFunc SetWindowResizable;

		public delegate bool GetWindowBorderlessFunc(IntPtr window);
		public static readonly GetWindowBorderlessFunc GetWindowBorderless;

		public delegate void SetWindowBorderlessFunc(IntPtr window, bool borderless);
		public static readonly SetWindowBorderlessFunc SetWindowBorderless;

		public delegate void SetWindowTitleFunc(IntPtr window, string title);
		public static readonly SetWindowTitleFunc SetWindowTitle;

		public delegate bool IsScreenKeyboardShownFunc(IntPtr window);
		public static readonly IsScreenKeyboardShownFunc IsScreenKeyboardShown;

		public delegate GraphicsAdapter RegisterGameFunc(Game game);
		public static readonly RegisterGameFunc RegisterGame;

		public delegate void UnregisterGameFunc(Game game);
		public static readonly UnregisterGameFunc UnregisterGame;

		public delegate void PollEventsFunc(
			Game game,
			ref GraphicsAdapter currentAdapter,
			bool[] textInputControlDown,
			ref bool textInputSuppress
		);
		public static readonly PollEventsFunc PollEvents;

		public delegate GraphicsAdapter[] GetGraphicsAdaptersFunc();
		public static readonly GetGraphicsAdaptersFunc GetGraphicsAdapters;

		public delegate DisplayMode GetCurrentDisplayModeFunc(int adapterIndex);
		public static readonly GetCurrentDisplayModeFunc GetCurrentDisplayMode;

		public delegate IntPtr GetMonitorHandleFunc(int adapterIndex);
		public static readonly GetMonitorHandleFunc GetMonitorHandle;

		public delegate string GetKeyNameFunc(Keys place);
		public static readonly GetKeyNameFunc GetKeyName;

		public delegate GamePadStyleEXT GetGamePadStyleFunc(int index);
		public static readonly GetGamePadStyleFunc GetGamePadStyle;

		public delegate Keys GetKeyFromScancodeFunc(Keys scancode);
		public static readonly GetKeyFromScancodeFunc GetKeyFromScancode;

		public delegate bool IsTextInputActiveFunc(IntPtr window);
		public static readonly IsTextInputActiveFunc IsTextInputActive;

		public delegate void StartTextInputFunc(IntPtr window);
		public static readonly StartTextInputFunc StartTextInput;

		public delegate void StopTextInputFunc(IntPtr window);
		public static readonly StopTextInputFunc StopTextInput;

		public delegate void SetTextInputRectangleFunc(IntPtr window, Rectangle rectangle);
		public static readonly SetTextInputRectangleFunc SetTextInputRectangle;

		public delegate void GetMouseStateFunc(
			IntPtr window,
			out int x,
			out int y,
			out ButtonState left,
			out ButtonState middle,
			out ButtonState right,
			out ButtonState x1,
			out ButtonState x2
		);
		public static readonly GetMouseStateFunc GetMouseState;

		public delegate void SetMousePositionFunc(
			IntPtr window,
			int x,
			int y
		);
		public static readonly SetMousePositionFunc SetMousePosition;

		public delegate void OnIsMouseVisibleChangedFunc(bool visible);
		public static readonly OnIsMouseVisibleChangedFunc OnIsMouseVisibleChanged;

		public delegate bool GetRelativeMouseModeFunc(IntPtr window);
		public static readonly GetRelativeMouseModeFunc GetRelativeMouseMode;

		public delegate void SetRelativeMouseModeFunc(IntPtr window, bool enable);
		public static readonly SetRelativeMouseModeFunc SetRelativeMouseMode;

		public delegate GamePadCapabilities GetGamePadCapabilitiesFunc(int index);
		public static readonly GetGamePadCapabilitiesFunc GetGamePadCapabilities;

		public delegate GamePadState GetGamePadStateFunc(
			int index,
			GamePadDeadZone deadZoneMode
		);
		public static readonly GetGamePadStateFunc GetGamePadState;

		public delegate bool SetGamePadVibrationFunc(
			int index,
			float leftMotor,
			float rightMotor
		);
		public static readonly SetGamePadVibrationFunc SetGamePadVibration;

		public delegate bool SetGamePadTriggerVibrationFunc(
			int index,
			float leftTrigger,
			float rightTrigger
		);
		public static readonly SetGamePadTriggerVibrationFunc SetGamePadTriggerVibration;

		public delegate string GetGamePadGUIDFunc(int index);
		public static readonly GetGamePadGUIDFunc GetGamePadGUID;

		public delegate void SetGamePadLightBarFunc(int index, Color color);
		public static readonly SetGamePadLightBarFunc SetGamePadLightBar;

		public delegate bool GetGamePadGyroFunc(int index, out Vector3 gyro);
		public static readonly GetGamePadGyroFunc GetGamePadGyro;

		public delegate bool GetGamePadAccelerometerFunc(int index, out Vector3 accel);
		public static readonly GetGamePadAccelerometerFunc GetGamePadAccelerometer;

		public delegate string GetStorageRootFunc();
		public static readonly GetStorageRootFunc GetStorageRoot;

		public delegate DriveInfo GetDriveInfoFunc(string storageRoot);
		public static readonly GetDriveInfoFunc GetDriveInfo;

		public delegate IntPtr ReadFileToPointerFunc(string path, out IntPtr size);
		public static readonly ReadFileToPointerFunc ReadFileToPointer;

		public delegate void FreeFilePointerFunc(IntPtr file);
		public static readonly FreeFilePointerFunc FreeFilePointer;

		public delegate void ShowRuntimeErrorFunc(GameWindow gameWindow, string message);
		public static readonly ShowRuntimeErrorFunc ShowRuntimeError;

		public delegate TouchPanelCapabilities GetTouchCapabilitiesFunc();
		public static readonly GetTouchCapabilitiesFunc GetTouchCapabilities;

		public delegate void UpdateTouchPanelStateFunc();
		public static readonly UpdateTouchPanelStateFunc UpdateTouchPanelState;

		public delegate int GetNumTouchFingersFunc();
		public static readonly GetNumTouchFingersFunc GetNumTouchFingers;

		public delegate bool SupportsOrientationChangesFunc();
		public static readonly SupportsOrientationChangesFunc SupportsOrientationChanges;

		public delegate bool NeedsPlatformMainLoopFunc();
		public static readonly NeedsPlatformMainLoopFunc NeedsPlatformMainLoop;

		public delegate void RunPlatformMainLoopFunc(Game game);
		public static readonly RunPlatformMainLoopFunc RunPlatformMainLoop;

		public delegate IntPtr WrapWindowFunc(IntPtr handle);
		public static readonly WrapWindowFunc WrapWindow;

		public delegate IntPtr UnwrapWindowFunc(IntPtr handle);
		public static readonly UnwrapWindowFunc UnwrapWindow;

		#endregion
	}
}
