"""Launch with python -m pcpsparty."""

import argparse
from . import OFFLINE_NOTICE
from .model import Party


def main():
    parser = argparse.ArgumentParser(description=OFFLINE_NOTICE)
    parser.add_argument("--self-test", action="store_true", help="Run the local model smoke check without Tk/display")
    args = parser.parse_args()
    if args.self_test:
        party = Party()
        party.join(party.create("Smoke test"))
        assert party.send("Local hello").text == "Local hello"
        assert party.mic_active
        party.select_mic_mode("ptt")
        assert party.press_ptt()
        party.focus_lost()
        assert not party.ptt_held
        party.leave()
        assert party.room is None
        print(OFFLINE_NOTICE)
        print("Local model smoke check passed.")
        return
    try:
        import tkinter as tk
        from .gui import PartyWindow
    except ImportError:
        parser.exit(1, "Tkinter is unavailable. Use a Python installation with Tk support.\n")
    try:
        root = tk.Tk()
    except tk.TclError:
        parser.exit(1, "A desktop display is required. Run on a desktop or use --self-test.\n")
    PartyWindow(root)
    root.mainloop()


if __name__ == "__main__":
    main()
