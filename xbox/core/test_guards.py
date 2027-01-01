"""Repository guards for the Xbox prototype (offline, standard library only).

These check *source text and generated files*. They do NOT compile C#/XAML and prove
nothing about Visual Studio, the Windows SDK or an Xbox console.
Run: python3 -m unittest discover -s xbox/core -v
"""
import importlib.util
import json
import os
import re
import tempfile
import unittest
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
XBOX = os.path.normpath(os.path.join(HERE, ".."))
APP = os.path.join(XBOX, "src", "SquadDock.Xbox")
CORE_CS = os.path.join(XBOX, "src", "SquadDock.Core")
MSBUILD_NS = "{http://schemas.microsoft.com/developer/msbuild/2003}"
APPX_NS = "{http://schemas.microsoft.com/appx/manifest/foundation/windows10}"

# Source that ships in the app or the pure core. Tests, docs and scripts are exempt.
SHIPPED_SOURCE_DIRS = (
    os.path.join(XBOX, "src"),
    os.path.join(XBOX, "core"),
)
SHIPPED_EXTENSIONS = (".cs", ".xaml", ".csproj", ".appxmanifest", ".py", ".json")
EXEMPT_FILES = {"test_state.py", "test_guards.py"}

FORBIDDEN = (
    "MediaCapture", "AudioGraph", "Windows.Media.Capture", "Windows.Media.Audio",
    "Windows.Media.SpeechRecognition", "Windows.Devices", "HttpClient", "WebRequest",
    "Windows.Web", "WebAuthenticationBroker", "Windows.Networking", "Windows.Security.Credentials",
    "Microsoft.Xbox", "Xbox.Services", "xboxlive", "playstation", "oauth", "bearer",
    "password", "access_token", "refresh_token", "api_key", "apikey", "socket", "urllib",
    "import requests", "DeviceCapability", "Launcher",
)


GENERATED_DIRS = {"bin", "obj", ".vs", "AppPackages", "BundleArtifacts", "__pycache__"}


def walk_sources(root_dir):
    """os.walk that skips build output (restore/build write URLs and keys there)."""
    for folder, dirs, files in os.walk(root_dir):
        dirs[:] = [d for d in dirs if d not in GENERATED_DIRS]
        yield folder, dirs, files


def shipped_files():
    for root_dir in SHIPPED_SOURCE_DIRS:
        for folder, _dirs, files in walk_sources(root_dir):
            for name in files:
                if name.endswith(SHIPPED_EXTENSIONS) and name not in EXEMPT_FILES:
                    yield os.path.join(folder, name)


def read(path):
    with open(path, encoding="utf-8") as handle:
        return handle.read()


def load_generator():
    path = os.path.join(XBOX, "tools", "generate_assets.py")
    spec = importlib.util.spec_from_file_location("generate_assets", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def luminance(hex_colour):
    channels = []
    for i in (1, 3, 5):
        c = int(hex_colour[i:i + 2], 16) / 255.0
        channels.append(c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4)
    return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2]


def contrast(a, b):
    la, lb = luminance(a), luminance(b)
    hi, lo = max(la, lb), min(la, lb)
    return (hi + 0.05) / (lo + 0.05)


class ManifestGuards(unittest.TestCase):
    def setUp(self):
        self.root = ET.parse(os.path.join(APP, "Package.appxmanifest")).getroot()

    def test_no_capabilities_declared(self):
        # No internetClient, no microphone, no webcam: the package cannot use them.
        self.assertIsNone(self.root.find(APPX_NS + "Capabilities"))
        text = read(os.path.join(APP, "Package.appxmanifest")).lower()
        self.assertNotIn("<capability", text)
        self.assertNotIn("<devicecapability", text)

    def test_placeholder_identity_and_x64(self):
        identity = self.root.find(APPX_NS + "Identity")
        self.assertIn("NonProduction", identity.get("Name"))
        self.assertIn("Placeholder", identity.get("Publisher"))
        self.assertEqual(identity.get("ProcessorArchitecture"), "x64")

    def test_minimum_os_is_14393_or_newer(self):
        family = self.root.find(APPX_NS + "Dependencies/" + APPX_NS + "TargetDeviceFamily")
        self.assertIn(family.get("Name"), ("Windows.Universal", "Windows.Xbox"))
        build = int(family.get("MinVersion").split(".")[2])
        self.assertGreaterEqual(build, 14393)

    def test_no_certificate_material_referenced(self):
        csproj = read(os.path.join(APP, "SquadDock.Xbox.csproj"))
        self.assertNotIn("<PackageCertificateKeyFile>", csproj)
        self.assertNotIn("<PackageCertificateThumbprint>", csproj)
        for folder, _dirs, files in walk_sources(XBOX):
            for name in files:
                if name.endswith("_TemporaryKey.pfx"):
                    continue  # Visual Studio's local test key: git-ignored, must never be committed
                self.assertFalse(name.endswith((".pfx", ".pem", ".key", ".snk", ".cer")), name)


class AssetGuards(unittest.TestCase):
    def test_manifest_and_csproj_assets_match_generator(self):
        generator = load_generator()
        manifest = read(os.path.join(APP, "Package.appxmanifest"))
        in_manifest = set(re.findall(r'Assets\\([A-Za-z0-9_.]+\.png)', manifest))
        csproj = read(os.path.join(APP, "SquadDock.Xbox.csproj"))
        in_csproj = set(re.findall(r'Content Include="Assets\\([A-Za-z0-9_.]+\.png)"', csproj))
        self.assertEqual(in_manifest, set(generator.ASSETS))
        self.assertEqual(in_csproj, set(generator.ASSETS))

    def test_generator_emits_valid_png_headers(self):
        generator = load_generator()
        with tempfile.TemporaryDirectory() as out:
            written = generator.generate(out)
            self.assertEqual(len(written), len(generator.ASSETS))
            for path in written:
                with open(path, "rb") as handle:
                    data = handle.read()
                width, height = generator.ASSETS[os.path.basename(path)]
                self.assertEqual(data[:8], b"\x89PNG\r\n\x1a\n")
                self.assertEqual(int.from_bytes(data[16:20], "big"), width)
                self.assertEqual(int.from_bytes(data[20:24], "big"), height)
                self.assertTrue(data.endswith(b"IEND\xaeB`\x82"))

    def test_svg_source_exists(self):
        self.assertTrue(os.path.isfile(os.path.join(XBOX, "assets-src", "logo.svg")))


class ProjectGuards(unittest.TestCase):
    def test_csproj_sources_exist(self):
        csproj = ET.parse(os.path.join(APP, "SquadDock.Xbox.csproj")).getroot()
        generated = re.compile(r"^Assets[\\/].+\.png$")
        for tag in ("Compile", "Content", "Page", "ApplicationDefinition", "EmbeddedResource", "AppxManifest"):
            for item in csproj.iter(MSBUILD_NS + tag):
                include = item.get("Include").replace("\\", os.sep)
                if generated.match(item.get("Include")):
                    continue
                self.assertTrue(os.path.isfile(os.path.normpath(os.path.join(APP, include))), include)

    def test_all_core_files_are_linked_into_the_app(self):
        csproj = read(os.path.join(APP, "SquadDock.Xbox.csproj"))
        for name in os.listdir(CORE_CS):
            if name.endswith(".cs"):
                self.assertIn("..\\SquadDock.Core\\" + name, csproj)

    def test_solution_and_conformance_project_exist(self):
        self.assertTrue(os.path.isfile(os.path.join(XBOX, "SquadDock.Xbox.sln")))
        self.assertTrue(os.path.isfile(os.path.join(
            XBOX, "tests", "SquadDock.Core.Conformance", "SquadDock.Core.Conformance.csproj")))


class BehaviourGuards(unittest.TestCase):
    def test_no_forbidden_apis_or_network_terms(self):
        checked = 0
        for path in shipped_files():
            text = read(path)
            # XAML/manifest schema namespaces are the only allowed URLs.
            stripped = re.sub(r"http://schemas\.[A-Za-z0-9./_-]+", "", text)
            stripped = re.sub(r"http://www\.w3\.org/[A-Za-z0-9./_-]+", "", stripped)
            lowered = stripped.lower()
            for term in FORBIDDEN:
                self.assertNotIn(term.lower(), lowered, "%s contains %r" % (path, term))
            self.assertNotIn("http", lowered, path)
            checked += 1
        self.assertGreater(checked, 10)

    def test_item_builders_set_automation_names(self):
        # Text-level check only: the item builders call SetName and the notice is a live region.
        code = read(os.path.join(APP, "MainPage.xaml.cs"))
        self.assertIn("AutomationProperties.SetName(button", code)
        self.assertIn("AutomationProperties.SetName(holder", code)
        self.assertIn("LiveSetting", read(os.path.join(APP, "MainPage.xaml")))

    def test_focus_is_not_colour_only(self):
        code = read(os.path.join(APP, "MainPage.xaml.cs"))
        self.assertIn("\\u25BA", code)          # text marker on the focused item
        self.assertIn("focused ? 6 : 2", code)  # thicker border as well as colour

    def test_app_opts_out_of_mouse_mode(self):
        self.assertIn('RequiresPointerMode="WhenRequested"', read(os.path.join(APP, "App.xaml")))

    def test_services_have_only_offline_implementations(self):
        services = read(os.path.join(CORE_CS, "Services.cs"))
        implementers = re.findall(r"class (\w+) : ([\w, ]+)", services)
        self.assertEqual(
            sorted(name for name, _ in implementers),
            ["OfflineFixtureService", "UnavailableAudioService"],
        )
        self.assertIn('get { return false; }', services)  # audio IsAvailable


class PaletteGuards(unittest.TestCase):
    def setUp(self):
        text = read(os.path.join(CORE_CS, "Palette.cs"))
        self.colours = dict(re.findall(r'public const string (\w+) = "(#[0-9A-Fa-f]{6})"', text))

    def test_text_contrast_at_least_7_to_1(self):
        for prefix in ("Normal", "HighContrast"):
            bg = self.colours[prefix + "Background"]
            surface = self.colours[prefix + "Surface"]
            for name in ("Text", "MutedText"):
                for ground in (bg, surface):
                    ratio = contrast(self.colours[prefix + name], ground)
                    self.assertGreaterEqual(ratio, 7.0, "%s%s on %s = %.2f" % (prefix, name, ground, ratio))
            notice = contrast(self.colours[prefix + "NoticeText"], self.colours[prefix + "NoticeBackground"])
            self.assertGreaterEqual(notice, 7.0, "%s notice = %.2f" % (prefix, notice))

    def test_focus_and_accent_contrast_at_least_3_to_1(self):
        for prefix in ("Normal", "HighContrast"):
            for ground in ("Background", "Surface"):
                for name in ("Focus", "Accent"):
                    ratio = contrast(self.colours[prefix + name], self.colours[prefix + ground])
                    self.assertGreaterEqual(ratio, 3.0, "%s%s on %s = %.2f" % (prefix, name, ground, ratio))


if __name__ == "__main__":
    unittest.main()
