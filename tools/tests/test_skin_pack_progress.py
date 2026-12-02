import contextlib
import importlib.util
import io
import json
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('skinpacks', Path(__file__).resolve().parents[1] / 'build-skin-packs-fast.py')
packs = importlib.util.module_from_spec(spec)
spec.loader.exec_module(packs)


class ProgressTests(unittest.TestCase):
    def setUp(self):
        self.args = SimpleNamespace(skins='', skip_chromas=False)
        self.entries = [
            dict(championKey='Annie', championId=1, skinNum=1, skinId=1001, chromaId=1010),
            dict(championKey='Annie', championId=1, skinNum=1, skinId=1001, chromaId=1011),
            dict(championKey='Annie', championId=1, skinNum=2, skinId=1002, chromaId=1001),
        ]

    def test_targets_deduplicate_base_skins_and_shared_chromas(self):
        targets = list(packs.planned_targets('Annie', self.entries, self.args))
        self.assertEqual(len(targets), 4)
        self.assertEqual(sum(kind == 'skin' for _, kind, _ in targets), 2)
        self.args.skip_chromas = True
        self.assertEqual(len(list(packs.planned_targets('Annie', self.entries, self.args))), 2)

    def test_counts_distinguish_reuse_failure_and_unavailable_without_double_counting(self):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            tracker = packs.BuildProgress(['Annie'], {'files': self.entries}, self.args)
            tracker.record('Annie', 'skin', 1001, 'Existing')
            tracker.record('Annie', 'skin', 1001, 'Generated')
            tracker.record('Annie', 'chroma', 1010, 'Generated')
            tracker.record('Annie', 'chroma', 1011, 'Failed')
            tracker.finish_champion('Annie')
            tracker.emit('completed', force=True)
        result = json.loads(output.getvalue().splitlines()[-1].removeprefix('@@SKINPACK_PROGRESS@@'))
        self.assertEqual((result['skinGenerated'], result['skinExisting'], result['skinSkipped']), (0, 1, 1))
        self.assertEqual((result['chromaGenerated'], result['chromaFailed']), (1, 1))
        self.assertEqual(result['championsCompleted'], 1)
        self.assertEqual(Path(result['outputDirectory']), Path(packs.LOCAL_PACKS))
        self.assertFalse(tracker.pending)

    def test_worker_exception_accounts_for_all_remaining_items(self):
        with contextlib.redirect_stdout(io.StringIO()):
            tracker = packs.BuildProgress(['Annie'], {'files': self.entries}, self.args)
            with patch.object(packs, 'PROGRESS', tracker), patch.object(packs, 'build_champion_packs', side_effect=OSError('bad input')):
                with self.assertRaises(OSError):
                    packs.build_champion('Annie', self.entries, {}, self.args, 1, 1)
        self.assertEqual(tracker.state['skinFailed'], 2)
        self.assertEqual(tracker.state['chromaFailed'], 2)
        self.assertEqual(tracker.state['championsCompleted'], 1)


if __name__ == '__main__':
    unittest.main()
