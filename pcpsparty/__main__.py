"""Launch with python -m pcpsparty."""

import argparse
from . import APP_NAME, APP_VERSION, OFFLINE_NOTICE
from .model import Party
from .feature_gates import live_capabilities


def main():
    parser = argparse.ArgumentParser(description=OFFLINE_NOTICE)
    parser.add_argument("--self-test", action="store_true", help="Run the local model smoke check without Tk/display")
    parser.add_argument("--version", action="version", version=f"{APP_NAME} {APP_VERSION}")
    parser.add_argument("--self-test-window", action="store_true", help="Open and close the offline Tk window without any network or audio")
    parser.add_argument("--self-test-mic", action="store_true", help="Run the visible local microphone diagnostic using synthetic levels only")
    parser.add_argument("--self-test-party-audio", action="store_true", help="Run synthetic capture/speaker cancellation checks offline")
    args = parser.parse_args()
    if args.self_test_party_audio:
        from .party_audio_smoke import run_party_audio_smoke
        run_party_audio_smoke()
        return
    if args.self_test:
        assert not live_capabilities()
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
    if args.self_test_mic:
        from .mic_smoke import run_mic_smoke
        run_mic_smoke(root, PartyWindow)
        return
    app = PartyWindow(root)
    if args.self_test_window:
        try:
            root.update_idletasks()
            root.update()
            assert APP_NAME in root.title()
            assert app.browser_demo is None
            assert app.tray is None
            assert app.mic_diagnostic is None
            import sys
            if getattr(sys, "frozen", False):
                assert app.party_bridge is None and app.party_timer is None
                assert not app.party_npsso.winfo_ismapped()
            assert not live_capabilities()
        finally:
            app.exit_app()
        return
    root.mainloop()


if __name__ == "__main__":
    main()
