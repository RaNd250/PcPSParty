# SquadDock native party bridge (compile-only)

AGPL-3.0-or-later. Targeted integration against chiaki-ng-core pin `d15662dce2b301b822911422d3f6dec84da98232`. The Anna Qwen draft was reviewed and corrected for exact upstream headers, listener passing, caller-owned signed-in state, and an independent explicit microphone gate. This is not a Sony login implementation or a shipped feature. It cannot be used without a legitimately signed-in caller-owned upstream `PsUser` and `PartyVoice` instance. No credentials, account access, network requests or provider initialization occur in the compile test. Existing audio and UI remain unchanged.

Compile offline with the pinned public headers and clang19/libc++:

```sh
clang++-19 -std=c++23 -stdlib=libc++ -Wall -Wextra -Werror -fsyntax-only -I /path/to/chiaki-ng-core/include native/chiaki-party/test_compile.cpp
```

A full native core link, authorized provider/session, Windows device media and real-party QA remain required. Do not enable this bridge from the GUI yet.
