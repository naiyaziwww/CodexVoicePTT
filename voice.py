# SPDX-License-Identifier: LicenseRef-MITNC-1.0
"""本地离线转写与定向投递。仅从父进程的匿名管道接收命令。"""
import contextlib
import json
import logging
import os
from pathlib import Path
import re
import sqlite3
import subprocess
import sys
import threading
import time
import uuid
import queue
from logging.handlers import RotatingFileHandler

import numpy as np
import sherpa_onnx
import sounddevice as sd
import webrtcvad

ROOT = Path(__file__).resolve().parent
HOME = Path(os.environ.get("CODEX_HOME") or Path.home() / ".codex").expanduser().resolve()
LOCK = threading.Lock()
LOG = logging.getLogger("ptt")
RATE = 16000


def emit(kind, **fields):
    with LOCK:
        print(json.dumps(dict(kind=kind, **fields), ensure_ascii=True), flush=True)


def status(code, note):
    # 不记录识别文本、音频、凭据、对话标题或对话 ID
    LOG.info("%s %s", code, note)
    emit("status", code=code, note=note)


def rows(db, sql, params):
    path = HOME / db
    with contextlib.closing(sqlite3.connect(path.as_uri()+"?mode=ro", uri=True, timeout=1)) as conn:
        return conn.execute(sql, params).fetchall()


def targets(tid=None):
    condition = "and id=?" if tid else "and (thread_source in ('agent_created_thread','user') or thread_source is null)"
    values = rows("state_5.sqlite", """
        select id,coalesce(nullif(name,''),nullif(title,''),'未命名')
        from threads where archived=0 and source in ('vscode','cli','exec') and agent_path is null
        """+condition+" order by updated_at desc limit 15", (tid,) if tid else ())
    return [{"id":i, "label":" ".join(t.split())[:40]} for i,t in values]


def inputs():
    return [{"id":d["name"],"label":d["name"]} for d in sd.query_devices()
            if d["hostapi"] == 0 and d["max_input_channels"]]


def device(name):
    if not name:
        return None  # 使用 PortAudio 当前默认输入
    match = [i for i,d in enumerate(sd.query_devices())
             if d["hostapi"] == 0 and d["max_input_channels"] and d["name"] == name]
    if len(match) != 1:
        raise ValueError("device")
    return match[0]


def cli():
    # 只运行官方安装的本地二进制，不把识别的文字插入 shell 命令
    root = Path(os.environ["APPDATA"])/"npm/node_modules/@openai/codex"
    suffix = "vendor/x86_64-pc-windows-msvc/bin/codex.exe"
    for path in (root/"node_modules/@openai/codex-win32-x64"/suffix,
                 root/suffix,root.parent/"codex-win32-x64"/suffix):
        if path.is_file():
            return str(path)
    raise FileNotFoundError("codex")


def run_cli(args, timeout=16):
    env = {k:v for k,v in os.environ.items() if not k.startswith("CODEX_")}
    env["CODEX_HOME"] = str(HOME)
    return subprocess.run([cli(),*args], stdin=subprocess.DEVNULL, capture_output=True,
                          text=True, encoding="utf-8", errors="replace", env=env,
                          creationflags=subprocess.CREATE_NO_WINDOW, cwd=ROOT, timeout=timeout)


def pending(tid, mid):
    return bool(rows("queue_1.sqlite",
                     "select 1 from queued_items where thread_id=? and id=?", (tid,mid)))


def busy(tid):
    data = rows("thread_history_1.sqlite",
                "select status from thread_turns where thread_id=? order by rollout_ordinal desc limit 1",(tid,))
    return bool(data and data[0][0] not in ("completed","failed","interrupted","cancelled"))


def send(tid, text):
    tid = str(uuid.UUID(tid))
    if not targets(tid):
        return "error","对话不可用，请重新绑定"
    args=["queue", "--thread", tid, "--message", text]
    try:
        if not busy(tid):
            if run_cli(["app-server","daemon","version"],6).returncode:
                run_cli(["app-server","daemon","start"],25)
            args.append("--resume")
    except Exception as e:
        LOG.warning("daemon %s",type(e).__name__)
    try:
        result = run_cli(args,timeout=35)
    except subprocess.TimeoutExpired:
        return "error","发送超时，请先检查对话，勿重复发送"
    match = re.search(r"Queued message ([0-9a-f-]{36}) for thread ([0-9a-f-]{36})",result.stdout)
    if result.returncode or not match or match[2]!=tid:
        return "error","投递未确认，请检查 Codex"
    mid=match[1]
    # 消息始终只入队一次。正在执行时等待 Codex 自己按顺序处理。
    try:
        for delay in (.2,.4,.7,1.1,1.5,1.5,1.5,2,2,2):
            time.sleep(delay)
            if not pending(tid,mid):
                return "sent","Codex 已取走消息"
            if busy(tid) or not OUTBOX.empty():
                return "sent","对话忙，消息已排队"
        return "pending","已排队，若未执行请打开该对话"
    except Exception as e:
        LOG.warning("queue check %s",type(e).__name__)
        return "pending","已排队，打开目标对话可继续"


OUTBOX=queue.Queue(maxsize=8)


def deliver():
    while True:
        target,text=OUTBOX.get()
        try:
            code,note=send(target,text)
        except Exception as exc:
            LOG.error("send %s",type(exc).__name__)
            code,note="error","投递未确认，请检查目标和 CLI"
        finally:
            del text
            OUTBOX.task_done()
        LOG.info("%s %s",code,note)
        emit("delivery",code=code,note=note)


def recognizer():
    return sherpa_onnx.OfflineRecognizer.from_sense_voice(
        model=str(ROOT/"model/model.int8.onnx"),tokens=str(ROOT/"model/tokens.txt"),
        language="auto", use_itn=True, provider="cpu", num_threads=3)


def transcribe(engine, data):
    # 每帧 20ms。过短、过静或非语音均丢弃。
    raw=np.frombuffer(data,dtype="<i2")
    if len(raw)<RATE*.45 or len(raw)>RATE*61:
        return ""
    frames=raw[:len(raw)//320*320].reshape(-1,320)
    vad=webrtcvad.Vad(2)
    rms=np.sqrt(np.mean(frames.astype(np.float32)**2,axis=1))
    speech=[i for i,f in enumerate(frames) if vad.is_speech(f.tobytes(),RATE) and rms[i]>55]
    if len(speech)<10 or np.max(rms)<110:
        return ""
    # 按自然停顿切开长句，控制本地识别的峰值内存
    start=max(0,speech[0]-12)
    end=min(len(frames),speech[-1]+18)
    texts=[]
    while start<end:
        stop=end if end-start<=1000 else start+700+int(np.argmin(rms[start+700:start+990]))
        chunk=frames[start:stop].reshape(-1).astype(np.float32)/32768
        stream=engine.create_stream()
        stream.accept_waveform(RATE,np.pad(chunk,(1600,4000)))
        engine.decode_stream(stream)
        if stream.result.event in ("","<|Speech|>"):
            texts.append(stream.result.text.strip())
        start=stop
    text=" ".join(" ".join(texts).split()).strip()
    if not re.search(r"[a-zA-Z0-9\u3400-\u9fff]",text) or len(text)>3000:
        return ""
    return text


class Recorder:
    def __init__(self, engine):
        self.engine=engine
        self.stream=None
        self.audio=bytearray()
        self.bad=False
        self.job=None
        self.timer=None

    def callback(self,indata,frames,when,flags):
        if flags.input_overflow or len(self.audio)>RATE*2*61:
            self.bad=True
        elif not self.bad:
            self.audio.extend(indata)

    def start(self, cmd):
        self.stop(False,quiet=True)
        self.job=cmd
        self.bad=False
        try:
            self.stream=sd.RawInputStream(device=device(cmd["mic"]),channels=1,samplerate=RATE,
                    dtype="int16",blocksize=320,latency="low",callback=self.callback)
            self.stream.start()
            status("record","正在录音，按 Esc 取消")
            self.timer=threading.Timer(62, self.timeout, args=(self.stream,))
            self.timer.daemon=True
            self.timer.start()
        except Exception as exc:
            self.stop(False,quiet=True)
            LOG.error("input %s",type(exc).__name__)
            status("error","麦克风不可用，请检查输入设备及权限")

    def timeout(self,stream):
        if self.stream is stream:
            self.bad=True
            with contextlib.suppress(Exception):
                stream.abort()
            status("error","录音超时，已取消")

    def stop(self,submit,quiet=False):
        if self.timer:
            self.timer.cancel()
            self.timer=None
        stream,self.stream=self.stream,None
        if stream:
            try:
                stream.abort()
            finally:
                stream.close()
        job,self.job=self.job,None
        data,self.audio=self.audio,bytearray()
        if not job:
            return
        if not submit:
            if not quiet:
                status("ready","已取消，未发送")
            return
        if self.bad:
            status("error","音频中断，未发送")
            return
        status("work","正在离线识别")
        text=transcribe(self.engine,data)
        del data
        if not text:
            status("ready","太短或未检测到语音，未发送")
        elif job.get("test", True) or not job.get("target"):
            emit("preview",text=text[:96])
            status("ready","试音完成，右键查看，未发送")
        else:
            if OUTBOX.full():
                status("error","待发队列已满，本条未发送")
            else:
                status("queued","正在投递，可继续按键")
                OUTBOX.put_nowait((job["target"],text))


def main():
    handler=RotatingFileHandler(ROOT/"worker.log",maxBytes=96000,backupCount=1,encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s %(message)s"))
    LOG.addHandler(handler)
    LOG.setLevel(logging.INFO)
    rec=Recorder(recognizer())
    threading.Thread(target=deliver,daemon=True).start()
    status("ready","就绪")
    try:
        for line in sys.stdin:
            try:
                cmd=json.loads(line)
                action=cmd["do"]
                if action=="quit":
                    break
                if action=="list":
                    threads, mics, note = [], [], ""
                    try:
                        threads = targets()
                    except sqlite3.Error:
                        note = "无法读取对话，请检查 Codex 和版本"
                    try:
                        mics = inputs()
                    except sd.PortAudioError:
                        note = "无法枚举麦克风，请检查设备"
                    emit("list", threads=threads, mics=mics, note=note)
                if action=="bind":
                    chosen=targets(str(uuid.UUID(cmd["target"])))
                    if chosen:
                        emit("bound",**chosen[0])
                    else:
                        status("error","对话不存在或已归档")
                if action=="record":
                    rec.start(cmd)
                if action in ("cancel","send"):
                    rec.stop(action=="send")
            except Exception as exc:
                LOG.error("worker %s",type(exc).__name__)
                rec.stop(False,quiet=True)
                status("error","处理未确认，请检查对话与设备")
    finally:
        rec.stop(False,quiet=True)
        OUTBOX.join()


if __name__=="__main__":
    main()
