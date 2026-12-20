# SPDX-License-Identifier: LicenseRef-MITNC-1.0
"""只从校验通过的官方包提取模型、词表和原始授权提示。"""
from hashlib import file_digest
from pathlib import Path
import shutil
import sys
import tarfile
from tempfile import TemporaryDirectory

MODEL = "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17"
SHA256 = "7d1efa2138a65b0b488df37f8b89e3d91a60676e416f515b952358d83dfd347e"
FILES = ("model.int8.onnx", "tokens.txt", "LICENSE")


def prepare(archive, dest):
    with archive.open("rb") as source:
        if file_digest(source, "sha256").hexdigest() != SHA256:
            raise ValueError("SenseVoice 压缩包 SHA-256 不符，未安装")
        source.seek(0)
        dest.mkdir(parents=True, exist_ok=True)
        with TemporaryDirectory(dir=dest) as temp:
            temp = Path(temp)
            with tarfile.open(fileobj=source, mode="r|bz2") as tar:
                for entry in tar:
                    name = Path(entry.name).name
                    if name not in FILES or entry.name != f"{MODEL}/{name}" or not entry.isfile():
                        continue
                    with tar.extractfile(entry) as src, (temp / name).open("xb") as out:
                        shutil.copyfileobj(src, out)
            if not all((temp / name).is_file() for name in FILES):
                raise ValueError("模型包缺少文件")
            for name in FILES:
                (temp / name).replace(dest / name)


if __name__ == "__main__":
    prepare(Path(sys.argv[1]), Path(__file__).resolve().parent / "build" / "model")
