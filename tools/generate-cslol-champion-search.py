from pathlib import Path
import runpy

runpy.run_path(str(Path(__file__).resolve().parent / 'resources/generate-cslol-champion-search.py'), run_name=__name__)
