"""Build the offline spelling assets. Python is not needed on the user's PC."""
import hashlib
import json
from pathlib import Path
import struct
import sys
import tempfile
import urllib.request

root = Path(__file__).resolve().parents[1]
base = 'https://huggingface.co/onnx-community/mmBERT-small-ONNX/resolve/80c30b260b8c60d411beb0255f11bf52d214e483/'


def verified(name, sha):
    cache = root / 'model-lab/models/mmBERT-small' / Path(name).name
    if cache.exists():
        data = cache.read_bytes()
    else:
        with urllib.request.urlopen(base + name, timeout=180) as response:
            data = response.read()
    if hashlib.sha256(data).hexdigest() != sha:
        raise ValueError('Invalid mmBERT asset: ' + name)
    return data


def build(directory):
    import onnx
    import numpy as np
    from onnx import helper, TensorProto, numpy_helper

    model = onnx.load_from_string(verified('onnx/model_int8.onnx',
        '4eedffa3a23a763a1b89e2b0dc10309b134a58fe744de706339b3881cf1edab6'))
    g = model.graph
    deq, mm, add = list(g.node)[-3:]
    transpose = next(n for n in g.node if n.output[0] == deq.input[0])
    weights = transpose.input[0]
    bias = next(x for x in add.input if x != mm.output[0])
    tensors = {w.name: w for w in g.initializer}
    width = tensors[weights].dims[1]
    state, scale, zero = mm.input[0], deq.input[1], deq.input[2]
    # Gather only the masked positions and requested vocabulary before decoding.
    del g.node[-3:]
    g.node.remove(transpose)
    for key in ('positions', 'vocab_ids'):
        g.input.append(helper.make_tensor_value_info(key, TensorProto.INT64, [key + '_count']))
    g.initializer.append(numpy_helper.from_array(np.array([-1, width], np.int64), 'flat_shape'))
    g.node.extend([
        helper.make_node('Reshape', [state, 'flat_shape'], ['flat_states']),
        helper.make_node('Gather', ['flat_states', 'positions'], ['masked_states'], axis=0),
        helper.make_node('Gather', [weights, 'vocab_ids'], ['chosen_q'], axis=0),
        helper.make_node('DequantizeLinear', ['chosen_q', scale, zero], ['chosen_w']),
        helper.make_node('Transpose', ['chosen_w'], ['chosen_wt'], perm=[1, 0]),
        helper.make_node('MatMul', ['masked_states', 'chosen_wt'], ['dot']),
        helper.make_node('Gather', [bias, 'vocab_ids'], ['chosen_b'], axis=0),
        helper.make_node('Add', ['dot', 'chosen_b'], ['scores']),
    ])
    del g.output[:]
    g.output.append(helper.make_tensor_value_info('scores', TensorProto.FLOAT,
                                                  ['positions_count', 'vocab_ids_count']))
    onnx.checker.check_model(model)
    onnx.save(model, directory / 'mmbert.onnx')
    tokenizer = json.loads(tokenizer_json())['model']
    vocab = tokenizer['vocab']
    chars = [(ord(c), i) for c, i in vocab.items() if len(c) == 1]
    with (directory / 'mmbert.bpe').open('wb') as f:
        f.write(b'KMB1')
        f.write(np.argsort(numpy_helper.to_array(tensors[bias]))[-2048:].astype('<i4').tobytes())
        f.write(struct.pack('<256i', *(vocab.get(f'<0x{i:02X}>', 3) for i in range(256))))
        f.write(struct.pack('<i', len(chars)))
        for c, i in chars:
            f.write(struct.pack('<ii', c, i))
        f.write(struct.pack('<i', len(tokenizer['merges'])))
        for a, b in tokenizer['merges']:
            f.write(struct.pack('<iii', vocab[a], vocab[b], vocab[a+b]))


def tokenizer_json():
    return verified('tokenizer.json', '609d8f4c067cd3950f88594c5a802616cea245823836ef5848ee4fc40aab5b6f')


if __name__ == '__main__':
    out = Path(sys.argv[1]) / 'models'
    out.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        build(Path(tmp))
        assets = json.loads(Path(__file__).with_name('assets.json').read_text(encoding='utf-8'))
        for name, digest in assets.items():
            with (Path(tmp) / name).open('rb') as file:
                if hashlib.file_digest(file, 'sha256').hexdigest() != digest:
                    raise ValueError('Unexpected spelling asset: ' + name)
        for file in Path(tmp).iterdir():
            file.replace(out / file.name)
