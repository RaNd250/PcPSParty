"""Pure in-memory demo state. No network, microphone or persistence."""

from dataclasses import dataclass, field


@dataclass(frozen=True)
class Message:
    author: str
    text: str


@dataclass
class Room:
    name: str
    simulated_peers: tuple[str, ...] = ()
    messages: list[Message] = field(default_factory=list)


class MockTransport:
    """A local simulated message store, deliberately not a network transport."""

    def send(self, room: Room, text: str) -> Message:
        message = Message("You (local)", text)
        room.messages.append(message)
        return message


class Party:
    def __init__(self) -> None:
        self.rooms = {
            "Weekend party": Room("Weekend party", ("Alex (mock)", "Sam (mock)")),
            "Game night": Room("Game night", ("Jo (mock)",)),
        }
        self.current: str | None = None
        self.muted = False
        self.mic_mode = "open"
        self.ptt_held = False
        self.transport = MockTransport()

    @property
    def room(self) -> Room | None:
        return self.rooms.get(self.current) if self.current else None

    @property
    def participants(self) -> tuple[str, ...]:
        return ("You (local)", *self.room.simulated_peers) if self.room else ()

    def create(self, name: str) -> str:
        name = name.strip()
        if not name or len(name) > 40:
            raise ValueError("Choose a room name of 1–40 characters.")
        if name.casefold() in {r.casefold() for r in self.rooms}:
            raise ValueError("A room with that name already exists.")
        self.rooms[name] = Room(name)
        return name

    def join(self, name: str) -> None:
        if name not in self.rooms:
            raise ValueError("Choose an existing demo room.")
        self.release_ptt()
        self.current = name

    def leave(self) -> None:
        self.release_ptt()
        self.current = None

    def send(self, text: str) -> Message:
        text = text.strip()
        if self.room is None:
            raise ValueError("Join a demo room first.")
        if not text or len(text) > 500:
            raise ValueError("Enter 1–500 characters.")
        return self.transport.send(self.room, text)

    def toggle_mute(self) -> None:
        self.muted = not self.muted
        if self.muted:
            self.release_ptt()

    @property
    def mic_active(self) -> bool:
        """Local indicator only. No audio device or recording exists."""
        return self.room is not None and not self.muted and (
            self.mic_mode == "open" or self.ptt_held
        )

    def select_mic_mode(self, mode: str) -> None:
        if mode not in ("open", "ptt"):
            raise ValueError("Choose Open Mic or Push to Talk.")
        self.release_ptt()
        self.mic_mode = mode

    def press_ptt(self) -> bool:
        self.ptt_held = self.room is not None and not self.muted and self.mic_mode == "ptt"
        return self.ptt_held

    def release_ptt(self) -> None:
        self.ptt_held = False

    def focus_lost(self) -> None:
        self.release_ptt()
