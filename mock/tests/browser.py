"""Run with Python, Playwright and its Chromium browser installed."""
import unittest
from pathlib import Path

from playwright.sync_api import expect, sync_playwright


class Preview(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        driver = sync_playwright().start()
        cls.addClassCleanup(driver.stop)
        cls.browser = driver.chromium.launch()
        cls.addClassCleanup(cls.browser.close)

    def setUp(self):
        self.page = self.browser.new_page(viewport={"width": 1280, "height": 720})
        self.addCleanup(self.page.close)
        self.errors = []
        self.page.on("pageerror", lambda error: self.errors.append(str(error)))
        self.page.goto((Path(__file__).resolve().parents[1] / "index.html").as_uri())
        self.pc = self.page.locator("#pc")
        self.beam = self.page.locator("#phone")
        self.glasses = self.page.locator("#viewer")

    def tearDown(self):
        self.assertEqual(self.errors, [])

    def press(self, scope, label):
        scope.get_by_role("button", name=label, exact=True).click()

    def simulate(self, scenario):
        self.page.get_by_label("Simulate a scenario").select_option(scenario)

    def test_remote_setup_and_permissions(self):
        self.page.set_viewport_size({"width": 390, "height": 844})
        self.page.get_by_role("link", name="Remote", exact=True).click()
        self.press(self.page, "First setup")
        self.press(self.page, "Connect")
        self.press(self.page, "Trust & connect")
        self.page.locator('[data-do="pair"]').click()
        expect(self.page.locator("#sheet .code")).to_have_text(self.page.locator("#desktop .code").inner_text())
        self.assertTrue(self.page.evaluate("document.body.scrollWidth <= innerWidth"))
        self.press(self.page, "Allow input")
        expect(self.page.locator("#sheet")).to_contain_text("PC approved")
        self.press(self.page, "Codes match")
        expect(self.page.locator('[data-do="input"] b')).to_have_text("On")
        for key in ("win", "glasses"):
            option = self.page.locator(f'[data-do="{key}"]')
            option.click()
            self.press(self.page, "Allow")
            expect(option.locator("b")).to_have_text("On")
        self.press(self.page, "Open remote")
        expect(self.page.locator(".attention")).to_have_count(0)
        self.press(self.page.locator("#remote"), "Settings")
        self.page.locator('[data-do="win"]').click()
        self.press(self.page, "Turn off")
        self.press(self.page, "Back")
        expect(self.page.locator(".attention")).to_have_count(1)

    def test_glasses_quick_settings_preserve_remote_mode(self):
        self.page.set_viewport_size({"width": 360, "height": 800})
        self.page.goto((Path(__file__).resolve().parents[1] / "remote.html").as_uri())
        remote = self.page.locator("#remote")
        self.press(remote, "Touchpad")
        self.press(remote, "Quick settings")
        sheet = self.page.locator("#sheet")
        expect(sheet.get_by_text("Neck compensation")).to_have_count(0)
        self.press(sheet, "3DoF")
        self.press(sheet, "50%")
        sheet.get_by_label("Glasses brightness").fill("6")
        sheet.get_by_label("Electrochromic dimming").fill("1")
        self.press(sheet, "Done")
        expect(remote.locator(".title")).to_contain_text("3DoF")
        expect(remote.locator(".modes .selected")).to_have_text("Touchpad")
        self.press(remote, "Quick settings")
        expect(sheet.get_by_role("button", name="50%", exact=True)).to_have_attribute("aria-pressed", "true")
        expect(sheet.get_by_label("Glasses brightness")).to_have_value("6")
        expect(sheet.get_by_label("Electrochromic dimming")).to_have_value("1")
        self.press(sheet, "6DoF")
        expect(sheet.get_by_text("Neck compensation")).to_have_count(0)
        self.press(sheet, "Done")
        expect(remote.locator(".title")).to_contain_text("6DoF")

    def test_remote_accessory_free_input_and_pair_retry(self):
        self.page.goto((Path(__file__).resolve().parents[1] / "remote.html").as_uri())
        remote = self.page.locator("#remote")
        self.press(remote, "Center Beam")
        expect(self.page.locator("output")).to_have_text("Beam centered")
        self.press(remote, "Recenter View")
        expect(self.page.locator("output")).to_have_text("View recentered")
        self.press(remote, "Touchpad")
        expect(remote.get_by_role("button", name="Center Beam")).to_have_count(0)
        expect(remote.get_by_role("button", name="VR paused")).to_be_disabled()
        pad = remote.locator(".touch").bounding_box()
        cursor = self.page.locator("#cursor")
        start = cursor.bounding_box()["x"]
        self.page.mouse.move(pad["x"] + 35, pad["y"] + 25)
        self.page.mouse.down()
        self.page.mouse.move(pad["x"] + 105, pad["y"] + 65)
        self.page.mouse.up()
        self.assertGreater(cursor.bounding_box()["x"], start)
        self.press(remote, "Ctrl")
        self.press(remote, "Left click")
        expect(self.page.locator("output")).to_have_text("Ctrl + Left click")
        self.press(remote, "Right click")
        expect(self.page.locator("output")).to_have_text("Right click")
        self.press(remote, "Settings")
        remote.locator('[data-do="input"]').click()
        self.press(self.page, "Forget pairing")
        self.press(remote, "Back")
        self.press(remote, "Keyboard")
        self.press(self.page, "Codes match")
        self.press(self.page, "Decline")
        expect(self.page.locator("#type")).to_have_count(0)
        self.press(self.page, "Try again")
        self.press(self.page, "Codes match")
        self.press(self.page, "Allow input")
        field = self.page.locator("#type")
        expect(remote.get_by_role("button", name="VR paused")).to_be_disabled()
        expect(field).to_be_focused()
        self.page.keyboard.insert_text("שלום 世界")
        expect(self.page.locator("#query")).to_have_text("שלום 世界")
        self.press(remote, "Ctrl")
        self.press(remote, "Shift")
        self.press(remote, "Esc")
        expect(self.page.locator("output")).to_have_text("Ctrl + Shift + Esc")
        expect(field).to_be_focused()
        self.press(remote, "Ctrl")
        field.press("c")
        expect(self.page.locator("output")).to_have_text("Ctrl + C")
        expect(field).to_have_value("שלום 世界")
        for direction in ("Left", "Up", "Down", "Right"):
            self.press(remote, "Shift")
            self.press(remote, direction + " arrow")
            expect(self.page.locator("output")).to_have_text("Shift + " + direction)
            expect(field).to_be_focused()
        self.press(remote, "Done")
        expect(remote.locator(".modes .selected")).to_have_text("Touchpad")

    def test_touchpad_swipe_locks_are_independent(self):
        self.page.goto((Path(__file__).resolve().parents[1] / "remote.html").as_uri())
        remote = self.page.locator("#remote")
        self.press(remote, "Touchpad")

        def lock(name):
            key = remote.get_by_role("button", name=name, exact=True)
            box = key.bounding_box()
            x, y = box["x"] + box["width"] / 2, box["y"] + 10
            self.page.mouse.move(x, y)
            self.page.mouse.down()
            self.page.mouse.move(x, y + 48, steps=4)
            self.page.mouse.up()
            expect(key.locator("svg")).to_be_visible()

        lock("Ctrl")
        self.press(remote, "Shift")
        self.press(remote, "Left click")
        expect(self.page.locator("output")).to_have_text("Ctrl + Shift + Left click")
        lock("Alt")
        self.press(remote, "Ctrl")
        self.press(remote, "Right click")
        expect(self.page.locator("output")).to_have_text("Alt + Right click")
        self.press(remote, "Alt")
        expect(remote.locator(".locked")).to_have_count(0)

    def test_remote_display_preferences_survive_reopening(self):
        self.page.goto((Path(__file__).resolve().parents[1] / "remote.html").as_uri())
        remote = self.page.locator("#remote")
        self.press(remote, "Settings")
        choices = {"height": "Eye", "warp": "2 m", "overlay": "Show", "targets": "Hide",
                   "zoom": "Fine Ctrl + wheel", "gain": "2×"}
        for key, value in choices.items():
            remote.locator(f'[data-do="{key}"]').click()
            self.press(self.page.locator("#sheet"), value)
        self.page.reload()
        expect(self.page.locator("#cursor")).to_have_count(0)
        self.press(remote, "Hands")
        expect(self.page.locator("#cursor")).to_have_count(0)
        self.press(remote, "Touchpad")
        expect(self.page.locator("#cursor")).to_be_visible()
        self.press(remote, "Settings")
        for key, value in choices.items():
            expect(remote.locator(f'[data-do="{key}"] b')).to_have_text(value)

    def test_pair_stream_and_reconnect(self):
        self.press(self.beam, "Connect")
        expect(self.pc).to_contain_text("192.168.1.63")
        self.press(self.pc, "Trust & connect")
        expect(self.beam).to_contain_text("Streaming · 6DoF")
        self.simulate("position")
        expect(self.pc).to_contain_text("3DoF")
        self.press(self.beam, "Mute")
        expect(self.pc).to_contain_text("Audio off")
        self.press(self.beam, "View in glasses")
        expect(self.glasses).to_contain_text("3DoF")
        self.simulate("position")
        expect(self.glasses).to_contain_text("6DoF")
        self.press(self.glasses, "VR scene")
        self.press(self.glasses, "Recenter")
        expect(self.glasses).to_contain_text("View recentered")
        self.press(self.glasses, "End stream")
        self.simulate("One Pro")
        self.press(self.beam, "Reconnect")
        expect(self.beam).to_contain_text("Streaming · 3DoF")
        self.press(self.pc, "End stream")
        self.press(self.pc, "Forget Beam Pro")
        self.press(self.beam, "Connect")
        expect(self.beam).to_contain_text("Approve on your PC")

    def test_discovery_manual_entry_and_rejection(self):
        self.page.set_viewport_size({"width": 360, "height": 740})
        self.press(self.beam, "Enter IP manually")
        ip = self.page.get_by_label("IPv4 address")
        ip.fill("192.168.1.999")
        self.press(self.beam, "Connect")
        expect(self.beam.get_by_role("alert")).to_contain_text("valid IPv4")
        ip.fill("192.168.1.2")
        self.press(self.beam, "Connect")
        expect(self.beam).to_contain_text("PC not found")
        self.press(self.beam, "Scan again")
        self.press(self.beam, "Enter IP manually")
        ip.fill("192.168.1.42")
        self.press(self.beam, "Connect")
        self.press(self.pc, "Decline")
        self.press(self.beam, "Try again")
        self.press(self.beam, "Cancel request")
        expect(self.pc).to_contain_text("Ready to connect")
        self.assertTrue(self.page.evaluate("document.body.scrollWidth <= innerWidth"))

    def test_stream_failure_and_recovery(self):
        self.simulate("steam")
        self.press(self.beam, "Connect")
        self.press(self.pc, "Trust & connect")
        expect(self.beam).to_contain_text("SteamVR unavailable")
        self.press(self.pc, "Restore SteamVR")
        expect(self.beam).to_contain_text("Streaming")
        self.simulate("network")
        expect(self.beam.get_by_role("button", name="Reconnect")).to_be_disabled()
        self.press(self.pc, "Restore network")
        self.press(self.beam, "Reconnect")
        expect(self.pc).to_contain_text("SteamVR running")
        self.simulate("unplug")
        expect(self.beam).to_contain_text("Plug in your glasses")
        expect(self.pc).to_contain_text("SteamVR standby")


if __name__ == "__main__":
    unittest.main()
