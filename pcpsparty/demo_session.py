"""Non-secret, short-lived rehearsal status. Never grants live capabilities."""
import time


class DemoSession:
    def __init__(self, clock=time.monotonic):
        self.clock = clock
        self.sign_out()

    def authorize(self):
        self._state = "confirm"
        self._deadline = self.clock() + 60

    @property
    def state(self):
        if self._state in ("confirm", "signed-in") and self.clock() >= self._deadline:
            self._state = "expired"
        return self._state

    def confirm(self):
        if self.state != "confirm":
            return False
        self._state = "signed-in"
        return True

    def sign_out(self):
        self._state = "signed-out"
        self._deadline = 0
