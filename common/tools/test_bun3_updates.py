import hashlib
import unittest

import bun3_updates as updates


class UpdateTests(unittest.TestCase):
    def test_stable_tags_only(self):
        tags = ["pkg/v1.9.0", "pkg/v1.10.0", "pkg/v2.0.0-beta", "other/v4.0.0"]
        self.assertEqual(updates.latest(tags, "pkg"), "1.10.0")
        self.assertIsNone(updates.latest(tags, "missing"))

    def test_digest(self):
        data = b"archive"
        updates.verify(data, "sha256:" + hashlib.sha256(data).hexdigest())
        with self.assertRaises(ValueError):
            updates.verify(data, "sha256:" + "0" * 64)

    def test_only_unpinned_direct_dependencies(self):
        url = "https://github.com/Bun3/bun3-kit.git?path=common/src/com.bun3.chat"
        self.assertEqual(updates.package_path("com.bun3.chat", url), "common/src/com.bun3.chat")
        for value in (url + "#v1", url + "/other", "file:local", url.replace("Bun3/", "fork/")):
            self.assertIsNone(updates.package_path("com.bun3.chat", value))

    def test_avoid_downgrade(self):
        self.assertFalse(updates.newer("0.2.0", "0.3.0"))
        self.assertFalse(updates.newer("0.2.0", "0.2.0"))
        self.assertTrue(updates.newer("0.10.0", "0.9.0"))
