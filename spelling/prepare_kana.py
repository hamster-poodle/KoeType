"""Build a read-only kana lattice for the two desktop hosts (standard library only)."""
from collections import defaultdict
import hashlib
from io import BytesIO
from pathlib import Path
import re
import struct
import sys
from tempfile import TemporaryDirectory
from urllib.request import urlopen

revision = '2b9916deb8204f121a91e6ddad7bf88f0567d706'
base = 'https://raw.githubusercontent.com/google/mozc/' + revision + '/'
cache = Path(__file__).resolve().parents[1] / 'model-lab/models/mozc'
sources = {
    'LICENSE': '44cdd923b91ea9199293abecc2762c70c87dbf1e581c027a94c416368d1a648c',
    'id.def': '07a05a268c3783b7e02b36e4aa591555a2dd19a1f3c93891576740761c154f2d',
    'connection_single_column.txt': '07aa59453223ecbff74739b5219da7bfdc6a3691a6f8a13a56fc2d4d509432c5',
    'dictionary00.txt': '039b20a4b438ab7093b5ac4cef156dac0b14b1a9085eaa8e2f1fb22be7c25e69',
    'dictionary01.txt': '520eff6061e4c5e353c9be3e5c1a15045073cf9f0a923dddac49a9ad326c1271',
    'dictionary02.txt': '179724de6225d211ccaff4b9cffc77bb3c0efdb741b8048d732cc21f5732c2f1',
    'dictionary03.txt': 'ce17e3b0bcc99e93f62bfffce2a90b949cbddd1888ae39f8eed5ce1e39db8886',
    'dictionary04.txt': '344ffdeb3e47da57bd61f205d44c7e603a3133c650efbe6fb2ebf1ba1d2cb85e',
    'dictionary05.txt': '9b19fc5846dd7cb99ce8c042b4323221c612fe7a4ad74dae76d8709b3f3a188f',
    'dictionary06.txt': '81fdbd1c2c43be71c9fb29008be4816f2b67077a19c3ce9360c6f7a9b0de983b',
    'dictionary07.txt': '22313f1e26bf6c79ae01e1097f64a610014025e3ae3de3ff9f0687084ec7f835',
    'dictionary08.txt': '65bb3f78f21dbe07597dbf484cdbf36a3d8a287c7eb02e32bdbb0523679d21bb',
    'dictionary09.txt': '4de999526072040953294b2b326db4a0064a2e896213246f6eb0969caf7cf5ce',
}


def verified(name):
    file = cache / name
    if file.exists():
        data = file.read_bytes()
    else:
        path = name if name == 'LICENSE' else 'src/data/dictionary_oss/' + name
        with urlopen(base + path, timeout=120) as response:
            data = response.read()
    if hashlib.sha256(data).hexdigest() != sources[name]:
        raise ValueError('Invalid Mozc asset: ' + name)
    return data


def build(file):
    pos = [line.split(' ', 1)[1] for line in verified('id.def').decode().splitlines()]
    reading = re.compile('[ぁ-ゖー]{1,16}')
    written = re.compile('[ぁ-ゖー一-鿿々ヶ]{1,16}')
    words = defaultdict(dict)
    for name in sources:
        if not name.startswith('dictionary'):
            continue
        for line in verified(name).decode().splitlines():
            key, left, right, cost, word = line.split('\t')[:5]
            if not reading.fullmatch(key) or not written.fullmatch(word):
                continue
            left, right, cost = int(left), int(right), int(cost)
            if cost > 8000:
                continue
            if '固有名詞' in pos[left] or '固有名詞' in pos[right]:
                cost += 900
            # Identical transitions share a single cheapest surface. The personal
            # dictionary, not this vocabulary, supplies alternatives to mmBERT.
            options = words[key]
            pair = left, right
            if pair not in options or options[pair][0] > cost:
                options[pair] = cost, word
    # Productive shop suffix; the OSS lexicon lists 屋 and さん separately.
    noun_suffix = pos.index('名詞,接尾,一般,*,*,*,*')
    honorific = pos.index('名詞,接尾,人名,*,*,*,*')
    words['やさん'][noun_suffix, honorific] = 1000, '屋さん'
    matrix = BytesIO(verified('connection_single_column.txt'))
    n = len(pos)
    assert int(matrix.readline()) == n
    with file.open('wb') as out:
        out.write(struct.pack('<4sII', b'KKC1', n, len(words)))
        out.write(bytes((int(x)+32)//64 for x in matrix))
        index = out.tell()
        assert index == 12+n*n
        out.seek(4*(len(words)+1), 1)
        offsets = []
        for key in sorted(words):
            offsets.append(out.tell())
            out.write(bytes([len(key)]) + key.encode('utf-16-le'))
            for (left, right), (cost, word) in sorted(words[key].items()):
                if pos[left].startswith('名詞,接尾,'):
                    left |= 0x8000
                out.write(struct.pack('<HHHB', left, right, cost, len(word)))
                out.write(word.encode('utf-16-le'))
        offsets.append(out.tell())
        out.seek(index)
        out.write(struct.pack(f'<{len(offsets)}I', *offsets))


if __name__ == '__main__':
    out = Path(sys.argv[1])
    for sub in ['models', 'licenses']:
        (out / sub).mkdir(exist_ok=True, parents=True)
    with TemporaryDirectory(dir=out) as tmp:
        license_file = Path(tmp) / 'Mozc-LICENSE.txt'
        license_file.write_bytes(verified('LICENSE'))
        model = Path(tmp) / 'kana.bin'
        build(model)
        digest = hashlib.sha256(model.read_bytes()).hexdigest()
        if digest != 'ca71d7f1b35fda3da106f002a340891db4a201b5c71e41a5bd62bfd0c29bedad':
            raise ValueError('Unexpected kana dictionary: ' + digest)
        print(model.name, model.stat().st_size, digest)
        license_file.replace(out / 'licenses' / license_file.name)
        model.replace(out / 'models' / model.name)
