from pathlib import Path
import runpy

runpy.run_path(str(Path(__file__).resolve().parent / 'resources/skin-effect-binding.py'), run_name=__name__)
