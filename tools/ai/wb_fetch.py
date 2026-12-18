"""
Fetches the pictures wb_train.py learns from: small JPEGs (at most 320 pixels a side) of the Unsplash Lite dataset
(free for commercial and non-commercial use, not to be redistributed: they stay in tools\\ai-data). The list of
pictures comes from the Hugging Face copy of the dataset's metadata (1aurent/unsplash-lite).

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\wb_fetch.py tools\\ai-data\\wb\\jpg [--quante N]
"""
import json
import os
import sys
import urllib.request
from concurrent.futures import ThreadPoolExecutor

ROWS = "https://datasets-server.huggingface.co/rows?dataset=1aurent/unsplash-lite&config=default&split=train&offset={}&length=100"


def get(url):
    with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "ScanGearTwo-wb-fetch"}), timeout=60) as r:
        return r.read()


def main(out, count):
    os.makedirs(out, exist_ok=True)
    urls = []
    for offset in range(0, count, 100):
        rows = json.loads(get(ROWS.format(offset)))["rows"]
        urls += [(r["row"]["photo"]["id"], r["row"]["photo"]["image_url"]) for r in rows]
        print(f"elenco: {len(urls)}", flush=True)

    def one(item):
        pid, url = item
        path = os.path.join(out, pid + ".jpg")
        if os.path.exists(path):
            return True
        if not url.startswith("https://images.unsplash.com/"):
            return False
        try:
            data = get(url + "?w=320&h=320&fit=max&fm=jpg&q=88")
        except OSError:
            return False
        with open(path, "wb") as f:
            f.write(data)
        return True

    with ThreadPoolExecutor(8) as pool:
        done = sum(pool.map(one, urls))
    print(f"scaricate {done} di {len(urls)}")


if __name__ == "__main__":
    main(sys.argv[1], int(sys.argv[sys.argv.index("--quante") + 1]) if "--quante" in sys.argv else 4000)
