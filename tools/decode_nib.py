import struct
import sys
import pathlib

def read_varint(buf, pos):
    val = 0
    shift = 0
    while pos < len(buf):
        b = buf[pos]
        pos += 1
        val |= (b & 0x7F) << shift
        if (b & 0x80) == 0:
            break
        shift += 7
    return val, pos

def decode_nib(path):
    data = pathlib.Path(path).read_bytes()
    if data[:10] != b"NIBArchive":
        return None
    header = struct.unpack_from("<10sIIIIIIII", data, 0)
    # header: magic(10), unk1, unk2, obj_count, obj_off, key_count, key_off, val_count, val_off, cls_count, cls_off
    # Actually NIBArchive header is 50 bytes: 10s + 10*I
    _, _, _, obj_count, obj_off, key_count, key_off, val_count, val_off, cls_count, cls_off = struct.unpack_from("<10sIIIIIIIIII", data, 0)

    # Decode keys
    keys = []
    pos = key_off
    for _ in range(key_count):
        klen, pos = read_varint(data, pos)
        keys.append(data[pos:pos+klen].decode("utf-8", errors="replace"))
        pos += klen

    # Decode values
    tokens = {}
    pos = val_off
    for _ in range(val_count):
        kidx, pos = read_varint(data, pos)
        vtype = data[pos]
        pos += 1
        key = keys[kidx] if kidx < len(keys) else f"key_{kidx}"
        val = None
        if vtype == 0: val = data[pos]; pos += 1
        elif vtype == 1: val = struct.unpack_from("<H", data, pos)[0]; pos += 2
        elif vtype == 2: val = struct.unpack_from("<I", data, pos)[0]; pos += 4
        elif vtype == 3: val = struct.unpack_from("<Q", data, pos)[0]; pos += 8
        elif vtype == 4: val = False
        elif vtype == 5: val = True
        elif vtype == 6: val = struct.unpack_from("<f", data, pos)[0]; pos += 4
        elif vtype == 7: val = struct.unpack_from("<d", data, pos)[0]; pos += 8
        elif vtype == 8:
            slen, pos = read_varint(data, pos)
            raw = data[pos:pos+slen]; pos += slen
            val = raw
        elif vtype == 9: val = None
        elif vtype == 10: val = struct.unpack_from("<I", data, pos)[0]; pos += 4
        else: break

        kl = key.lower()
        if any(t in kl for t in ("radius", "margin", "spacing", "padding", "height", "width", "material", "alpha", "size", "constant")):
            if isinstance(val, (int, float)) and not isinstance(val, bool):
                tokens.setdefault(key, set()).add(round(val, 3) if isinstance(val, float) else val)
    return tokens

if __name__ == "__main__":
    root = pathlib.Path(r"c:\379\theSafariProject\realPkg")
    nibs = list(root.rglob("*.nib"))
    out = ["# Design Tokens (from realPkg NIBArchive)", ""]
    for nib in sorted(nibs)[:40]:
        try:
            toks = decode_nib(nib)
            if toks:
                rel = nib.relative_to(root)
                out.append(f"## `{rel}`")
                for k in sorted(toks):
                    vals = ", ".join(str(v) for v in sorted(toks[k])[:6])
                    out.append(f"- `{k}`: {vals}")
                out.append("")
        except Exception:
            pass
    pathlib.Path(r"c:\379\theSafariProject\Meridian\spec\design-tokens.md").write_text("\n".join(out), encoding="utf-8")
    print(f"Decoded {len(nibs)} nibs, wrote spec/design-tokens.md")
