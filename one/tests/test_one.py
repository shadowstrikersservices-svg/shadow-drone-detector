"""The combined tool decodes Remote ID and draws it on the current 5D box."""

from __future__ import annotations

import json
import os
import sys
import unittest
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

import odid
from engine import DetectorEngine
from radar_box import RadarBoard
from server import DashboardServer
from shadow import seed_demo


class PcMonitorTests(unittest.TestCase):
    def test_this_machine_has_no_wifi_adapter_and_no_dongle(self) -> None:
        import os
        import tempfile

        from pc_monitor import is_safe_monitor_frame, pc_wireless_interfaces, sdr_dongle_plugged_in

        self.assertEqual(pc_wireless_interfaces(), [])
        self.assertIsNone(sdr_dongle_plugged_in())
        self.assertFalse(is_safe_monitor_frame({"frame_type": 2, "subtype": 0}))
        self.assertTrue(is_safe_monitor_frame({"frame_type": 0, "subtype": 8}))
        with tempfile.TemporaryDirectory() as root:
            node = os.path.join(root, "1-1")
            os.makedirs(node)
            with open(os.path.join(node, "idVendor"), "w", encoding="ascii") as handle:
                handle.write("0bda\n")
            with open(os.path.join(node, "idProduct"), "w", encoding="ascii") as handle:
                handle.write("2838\n")
            self.assertEqual(sdr_dongle_plugged_in(root), "RTL2838")
            self.assertEqual(pc_wireless_interfaces(root), [])

    def test_netsh_reads_the_pc_radio(self) -> None:
        from pc_monitor import parse_netsh_networks

        rows = parse_netsh_networks(
            "SSID 1 : DJI-Mavic-42\n    BSSID 1 : 60:60:1f:11:22:33\n         Signal : 80%\n         Channel : 6\n"
        )
        self.assertEqual(rows[0]["ssid"], "DJI-Mavic-42")
        self.assertEqual(rows[0]["channel"], 6)
        self.assertEqual(rows[0]["bssid"], "60:60:1f:11:22:33")


class OdidTests(unittest.TestCase):
    def test_basic_id_and_location_roundtrip(self) -> None:
        basic = odid.decode_message(odid.encode_basic_id("1581F4XFC23A0001", ua_type=2))
        self.assertIsNotNone(basic)
        assert basic is not None
        self.assertEqual(basic["uas_id"], "1581F4XFC23A0001")
        self.assertEqual(basic["type"], odid.ODID_MSG_BASIC_ID)
        location = odid.decode_message(odid.encode_location(41.8799, -87.6298, 260.0, 12.0, 18))
        self.assertIsNotNone(location)
        assert location is not None
        self.assertAlmostEqual(location["latitude"], 41.8799, places=5)
        self.assertAlmostEqual(location["longitude"], -87.6298, places=5)
        self.assertAlmostEqual(location["altitude_geo_m"], 260.0, delta=1.0)

    def test_ble_and_wifi_carry_the_same_message(self) -> None:
        basic = odid.encode_basic_id("N172SS", ua_type=1)
        ble = odid.decode_ble_service_data(bytes([0x0D, 3]) + basic)
        leaves = odid.flatten_messages(ble)
        self.assertEqual(leaves[0]["uas_id"], "N172SS")
        vendor = bytes.fromhex("FA0BBC") + bytes([0x0D, 1]) + basic
        ies = bytes([221, len(vendor)]) + vendor
        messages = odid.messages_from_wifi_beacon_ies(ies)
        self.assertEqual(messages[0]["uas_id"], "N172SS")
        self.assertIn("N172SS", odid.summarize(messages[0]))


class OneToolTests(unittest.TestCase):
    def test_demo_box_keeps_pictures_and_hides_plain_wifi(self) -> None:
        engine = DetectorEngine(demo=True)
        board = RadarBoard()
        seed_demo(engine, board)
        state = engine.snapshot()
        self.assertGreaterEqual(state["stats"]["drones_total"], 2)
        self.assertTrue(state["stats"]["gps_fix"])
        self.assertGreater(state["stats"]["wifi_remote_id_hits"], 0)
        radar = board.view(state)
        words = {item["word"] for item in radar["contacts"]}
        photos = {item["photo"] for item in radar["contacts"]}
        self.assertIn("drone", words)
        self.assertIn("aircraft", words)
        self.assertIn("possible drone", words)
        self.assertIn("mavic.jpg", photos)
        self.assertIn("sub.jpg", photos)
        wifi_cards = [item for item in radar["contacts"] if item["why"] == "possible drone"]
        self.assertTrue(wifi_cards)
        self.assertTrue(all(item["word"] == "possible drone" for item in wifi_cards))
        names = " ".join(item["ssid"] for item in radar["contacts"])
        self.assertNotIn("Starbucks", names)
        self.assertTrue(radar["echoDetected"])
        self.assertAlmostEqual(radar["pingIntervalMs"], 3000, delta=1)

    def test_dashboard_serves_the_box_and_accepts_the_windows_radar(self) -> None:
        engine = DetectorEngine(demo=True)
        board = RadarBoard()
        seed_demo(engine, board)
        server = DashboardServer(engine, board, host="127.0.0.1", port=0)
        server.start()
        try:
            page = urllib.request.urlopen(server.address, timeout=5).read().decode("utf-8")
            self.assertIn("5D BOX", page)
            self.assertIn("Mic gain stays on the jack.", page)
            state = json.loads(urllib.request.urlopen(server.address + "api/state", timeout=5).read())
            self.assertEqual(state["version"], "1.6.0")
            self.assertTrue(state["radar"]["contacts"])
            image = urllib.request.urlopen(server.address + "images/sub.jpg", timeout=5)
            self.assertEqual(image.headers.get("Content-Type"), "image/jpeg")
            self.assertGreater(len(image.read()), 1000)
            body = json.dumps(
                {
                    "echoDetected": True,
                    "echoRangeMeters": 40,
                    "route": "AUX speaker Realtek mic jack shared",
                    "pingSpeed": 0.2,
                    "echoSensitivity": 0.9,
                    "contacts": [
                        {
                            "kind": "submarine",
                            "ssid": "LIVE-SUB",
                            "bssid": "00:11:22:33:44:55",
                            "signal": -55,
                            "rangeMeters": 40,
                            "domain": "sea",
                            "pinned": True,
                            "why": "current radar",
                            "cellColumn": 3,
                            "cellRow": 8,
                        }
                    ],
                }
            ).encode("utf-8")
            request = urllib.request.Request(
                server.address + "api/radar",
                data=body,
                headers={"Content-Type": "application/json"},
            )
            self.assertEqual(json.loads(urllib.request.urlopen(request, timeout=5).read())["ok"], True)
            updated = json.loads(urllib.request.urlopen(server.address + "api/state", timeout=5).read())
            ssids = [item["ssid"] for item in updated["radar"]["contacts"]]
            self.assertIn("LIVE-SUB", ssids)
            self.assertEqual(updated["radar"]["route"], "AUX speaker Realtek mic jack shared")
            self.assertAlmostEqual(updated["radar"]["echoRangeMeters"], 40)
        finally:
            server.stop()


if __name__ == "__main__":
    unittest.main()
