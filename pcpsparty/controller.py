"""Optional local SDL2 button input. No microphone, network or device writes."""

import ctypes
import ctypes.util
import os
from pathlib import Path
from dataclasses import dataclass

# Public SDL2 C API enum values; MISC1 maps to the PS5 microphone button.
# https://wiki.libsdl.org/SDL2/SDL_GameControllerButton
MISC1 = 15
RIGHT_SHOULDER = 10
TYPE_PS5 = 7
INIT_GAMECONTROLLER = 0x2000


@dataclass(frozen=True)
class Device:
    index: int
    instance: int
    name: str


class ControllerEdges:
    """Neutral-before-press gating prevents a stale hold from changing state."""

    def __init__(self):
        self.mute_ready = self.ptt_ready = False
        self.ptt_owned = False

    def reset(self, party):
        if self.ptt_owned:
            party.release_ptt()
        self.mute_ready = self.ptt_ready = self.ptt_owned = False

    def update(self, party, *, active, mute_down, ptt_down, ptt_enabled=False):
        if not active or party.room is None:
            self.reset(party)
            return
        if not mute_down:
            self.mute_ready = True
        elif self.mute_ready:
            self.mute_ready = False
            party.toggle_mute()
        if not ptt_enabled or party.mic_mode != "ptt":
            if self.ptt_owned:
                party.release_ptt()
            self.ptt_owned = self.ptt_ready = False
            return
        if not ptt_down:
            if self.ptt_owned:
                party.release_ptt()
            self.ptt_owned = False
            self.ptt_ready = True
        elif self.ptt_ready:
            self.ptt_ready = False
            self.ptt_owned = party.press_ptt()


class SDLDualSense:
    """Read SDL2 game-controller inputs only, on explicit user opt-in."""

    def __init__(self):
        # On Windows use a user-provided absolute SDL2.dll from the official
        # release; do not load DLLs from the current directory implicitly.
        path = os.environ.get("SQUADDOCK_SDL2") or os.environ.get("PCPSPARTY_SDL2")
        if path:
            p = Path(path).expanduser()
            if not p.is_absolute() or not p.is_file():
                raise RuntimeError("SQUADDOCK_SDL2 (or legacy PCPSPARTY_SDL2) must point to an existing absolute SDL2 library path.")
            path = str(p)
        elif os.name == "nt":
            raise RuntimeError("Set SQUADDOCK_SDL2 to your official SDL2.dll path (legacy PCPSPARTY_SDL2 is also supported).")
        else:
            path = ctypes.util.find_library("SDL2-2.0") or ctypes.util.find_library("SDL2")
        if not path:
            raise RuntimeError("Optional SDL2 runtime not found.")
        try:
            self.lib = ctypes.CDLL(path)
            self._bind()
        except (OSError, AttributeError) as exc:
            raise RuntimeError("SDL2 2.0.14 or newer is required for controller input.") from exc
        self.handle = None
        self.has_mute = self.has_ptt = False
        self.initialized = self.lib.SDL_InitSubSystem(INIT_GAMECONTROLLER) == 0
        if not self.initialized:
            raise RuntimeError("SDL2 could not initialize controller input.")

    def _bind(self):
        c = ctypes
        def bind(name, result, *args):
            fn = getattr(self.lib, name)
            fn.restype = result
            fn.argtypes = args
        bind("SDL_InitSubSystem", c.c_int, c.c_uint32)
        bind("SDL_QuitSubSystem", None, c.c_uint32)
        bind("SDL_NumJoysticks", c.c_int)
        bind("SDL_IsGameController", c.c_int, c.c_int)
        bind("SDL_GameControllerTypeForIndex", c.c_int, c.c_int)
        bind("SDL_GameControllerNameForIndex", c.c_char_p, c.c_int)
        bind("SDL_JoystickGetDeviceInstanceID", c.c_int32, c.c_int)
        bind("SDL_GameControllerOpen", c.c_void_p, c.c_int)
        bind("SDL_GameControllerGetType", c.c_int, c.c_void_p)
        bind("SDL_GameControllerGetJoystick", c.c_void_p, c.c_void_p)
        bind("SDL_JoystickInstanceID", c.c_int32, c.c_void_p)
        bind("SDL_GameControllerHasButton", c.c_int, c.c_void_p, c.c_int)
        bind("SDL_GameControllerGetAttached", c.c_int, c.c_void_p)
        bind("SDL_GameControllerGetButton", c.c_uint8, c.c_void_p, c.c_int)
        bind("SDL_GameControllerUpdate", None)
        bind("SDL_GameControllerClose", None, c.c_void_p)

    def devices(self):
        self.lib.SDL_GameControllerUpdate()
        result = []
        for i in range(max(0, self.lib.SDL_NumJoysticks())):
            if (self.lib.SDL_IsGameController(i)
                    and self.lib.SDL_GameControllerTypeForIndex(i) == TYPE_PS5):
                name = self.lib.SDL_GameControllerNameForIndex(i)
                instance = self.lib.SDL_JoystickGetDeviceInstanceID(i)
                if instance >= 0:
                    result.append(Device(i, instance, (name or b"PS5 controller").decode("utf-8", "replace")))
        return result

    def open(self, device: Device):
        if self.handle:
            raise RuntimeError("Disable controller input before selecting again.")
        # Device indices can change when USB/BT devices connect or disconnect.
        if self.lib.SDL_JoystickGetDeviceInstanceID(device.index) != device.instance:
            raise RuntimeError("Controller list changed; select again.")
        handle = self.lib.SDL_GameControllerOpen(device.index)
        if not handle:
            raise RuntimeError("Could not open selected controller.")
        joystick = self.lib.SDL_GameControllerGetJoystick(handle)
        if (not joystick or self.lib.SDL_JoystickInstanceID(joystick) != device.instance
                or self.lib.SDL_GameControllerGetType(handle) != TYPE_PS5):
            self.lib.SDL_GameControllerClose(handle)
            raise RuntimeError("Selected controller changed; select again.")
        self.handle = handle
        self.has_mute = bool(self.lib.SDL_GameControllerHasButton(handle, MISC1))
        self.has_ptt = bool(self.lib.SDL_GameControllerHasButton(handle, RIGHT_SHOULDER))

    def poll(self):
        self.lib.SDL_GameControllerUpdate()
        if not self.handle or not self.lib.SDL_GameControllerGetAttached(self.handle):
            return None
        return (self.has_mute and bool(self.lib.SDL_GameControllerGetButton(self.handle, MISC1)),
                self.has_ptt and bool(self.lib.SDL_GameControllerGetButton(self.handle, RIGHT_SHOULDER)))

    def close(self):
        if self.handle:
            self.lib.SDL_GameControllerClose(self.handle)
            self.handle = None
        if self.initialized:
            self.lib.SDL_QuitSubSystem(INIT_GAMECONTROLLER)
            self.initialized = False
