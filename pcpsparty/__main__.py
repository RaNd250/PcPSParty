"""Launch with python -m pcpsparty."""

import argparse
from . import APP_NAME, APP_VERSION, OFFLINE_NOTICE


def main():
    parser = argparse.ArgumentParser(description=OFFLINE_NOTICE)
    parser.add_argument("--self-test", action="store_true", help="Run offline sanity checks (version shape, bridge text/JSON decoding) without Tk, devices or network")
    parser.add_argument("--version", action="version", version=f"{APP_NAME} {APP_VERSION}")
    parser.add_argument("--self-test-window", action="store_true", help="Open and close the Tk window without any network or audio")
    parser.add_argument("--self-test-mic", action="store_true", help="Run the visible local microphone diagnostic using synthetic levels only")
    parser.add_argument("--self-test-party-audio", action="store_true", help="Run synthetic capture/speaker cancellation checks offline")
    parser.add_argument("--self-test-bridge", action="store_true", help="Load the native party bridge (frozen: only the bundled bridge/ folder) without Tk; exit non-zero when unavailable")
    args = parser.parse_args()
    if args.self_test_bridge:
        from . import squadbridge
        bridge, reason = squadbridge.load()
        if bridge is None:
            parser.exit(1, f"Native party bridge unavailable: {reason}\n")
        print(f"Native party bridge loaded from {bridge.library_path}.")
        bridge.close()
        return
    if args.self_test_party_audio:
        from .party_audio_smoke import run_party_audio_smoke
        run_party_audio_smoke()
        return
    if args.self_test:
        # Offline sanity: the release-signature version shape, bridge error
        # texts and status/friends/invitations JSON decoding, and the silence
        # frame the send path uses. No Tk, devices or network involved.
        import re
        from . import squadbridge
        assert re.fullmatch(r"\d+\.\d+\.\d+\.\d+", APP_VERSION), APP_VERSION
        assert OFFLINE_NOTICE
        assert squadbridge.error_text(squadbridge.SB_ERR_NOT_SIGNED_IN) == "sign in first"
        assert squadbridge.error_text(squadbridge.SB_ERR_INTERNAL)
        status = squadbridge.parse_status(
            '{"signed_in": true, "party": {"party_id": "p1", "stage": "live",'
            ' "microphone_muted": false,'
            ' "members": [{"account_id": "7", "online_id": "me", "you": true}]}}')
        assert status and status["party"]["party_id"] == "p1"
        assert "p1" in squadbridge.format_status(status)
        friends = squadbridge.parse_friends(
            '[{"account_id": "7", "online_id": "me", "avatar_url": "https://x/a.png",'
            ' "online": true, "playing": ""}]')
        assert friends and friends[0]["account_id"] == "7"
        invites = squadbridge.parse_invitations("[]")
        assert invites == []
        frame = squadbridge.silence_frame()
        assert len(frame) == squadbridge.SAMPLES_PER_FRAME * 2  # int16 mono
        assert set(frame) == {0}
        assert squadbridge.parse_status("not json") is None
        print(OFFLINE_NOTICE)
        print("Offline sanity check passed.")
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
            assert app.tray is None
            assert app.mic_diagnostic is None
            import sys
            if getattr(sys, "frozen", False):
                # A packaged client must have loaded the research bridge
                # bundled beside the executable; the party section is live
                # in the package (research build; sessions stay in memory).
                assert app.party_bridge is not None, "bundled party bridge did not load"
            assert app.party_timer is not None
        finally:
            app.exit_app()
        return
    root.mainloop()


if __name__ == "__main__":
    main()