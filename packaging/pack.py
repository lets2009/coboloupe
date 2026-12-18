"""配布用の書庫を作る（Mac・Linux 向けは実行属性を付けるため Python で作る）。
使い方:
  python packaging/pack.py zip <元フォルダ> <出力.zip> [実行ファイルの相対パス ...]
  python packaging/pack.py tgz <元フォルダ> <出力.tar.gz> [実行ファイルの相対パス ...]
元フォルダ自体を書庫の最上位に入れる（例: CoboLoupe.app/…）。
"""
import os, sys, tarfile, zipfile, time

def walk(src):
    base = os.path.dirname(os.path.abspath(src))
    for root, dirs, files in os.walk(src):
        dirs.sort()
        rel_root = os.path.relpath(root, base).replace(os.sep, "/")
        yield rel_root + "/", None
        for f in sorted(files):
            p = os.path.join(root, f)
            yield os.path.relpath(p, base).replace(os.sep, "/"), p

def main():
    kind, src, out, *execs = sys.argv[1:]
    top = os.path.basename(os.path.abspath(src))
    exec_set = {top + "/" + e.replace("\\", "/") for e in execs}
    if kind == "zip":
        with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for name, path in walk(src):
                info = zipfile.ZipInfo(name, time.localtime(time.time())[:6])
                info.create_system = 3  # Unix（属性を有効にする）
                if path is None:
                    info.external_attr = (0o40755 << 16) | 0x10
                    z.writestr(info, b"")
                else:
                    mode = 0o100755 if name in exec_set else 0o100644
                    info.external_attr = mode << 16
                    info.compress_type = zipfile.ZIP_DEFLATED
                    with open(path, "rb") as fh:
                        z.writestr(info, fh.read())
    elif kind == "tgz":
        def fix(ti):
            ti.uid = ti.gid = 0; ti.uname = ti.gname = ""
            if ti.isdir(): ti.mode = 0o755
            else: ti.mode = 0o755 if ti.name in exec_set else 0o644
            return ti
        with tarfile.open(out, "w:gz") as t:
            t.add(src, arcname=top, filter=fix)
    else:
        raise SystemExit("zip か tgz を指定してください")
    missing = [e for e in exec_set if not os.path.exists(os.path.join(os.path.dirname(os.path.abspath(src)), e))]
    if missing: raise SystemExit("実行ファイルが見つかりません: " + ", ".join(missing))

if __name__ == "__main__":
    main()
