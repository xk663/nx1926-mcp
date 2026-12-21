"""One framed RPC per local connection. Lost replies never trigger a replay."""
import asyncio
import json
import os
import uuid
from contextvars import ContextVar
from time import monotonic
from pathlib import Path

TIMEOUTS = json.loads(Path(__file__).with_name('timeouts.json').read_text('utf-8'))
SOLVES = ('cae_solve', 'cae_solve_mesh', 'cae_solve_distributed', 'cae_solve_native')
DEADLINE = ContextVar('nx_tool_deadline', default=None)
if not (all(type(v) is int and v > 0 for v in TIMEOUTS.values())
        and TIMEOUTS['solver'] < TIMEOUTS['solve']
        and TIMEOUTS['read'] <= TIMEOUTS['status'] < TIMEOUTS['write'] <= TIMEOUTS['workflow'] <= TIMEOUTS['normal']
        and max(TIMEOUTS['normal'], TIMEOUTS['solve']) + TIMEOUTS['recovery'] < TIMEOUTS['tool'] < TIMEOUTS['host']):
    raise ValueError('Invalid NX timeout hierarchy')

LIMIT = 256 * 1024
MAX_REPLY = 4 * 1024 * 1024
UNCERTAIN = {"TIMEOUT", "DISCONNECTED", "BAD_RESPONSE", "ID_MISMATCH", "RESULT_TOO_LARGE", "DUPLICATE_ID"}


def error(rid, code, message, hint):
    return {"id": rid, "ok": False, "error": {"code": code, "message": message, "hint": hint}}


class Client:
    def __init__(self, port=None, token=None):
        self.port = port or int(os.getenv("NX_BRIDGE_PORT", "49527"))
        self.token = token
        self.lock = asyncio.Lock()

    async def call(self, op, params=None, timeout=None, request_id=None):
        rid = request_id or uuid.uuid4().hex
        control = op in ('sys.request_status', 'sys.cancel', 'sys.ping')
        kind = 'control' if control else 'status' if op == 'sys.status' else 'solve' if op in SOLVES else 'normal'
        budget = TIMEOUTS[kind] if timeout is None else min(timeout, TIMEOUTS[kind])
        deadline = monotonic() + budget
        if DEADLINE.get() is not None:
            deadline = min(deadline, DEADLINE.get() - (0 if control else TIMEOUTS['recovery']))
        try:
            token = self.token or (Path(os.environ["APPDATA"]) / "nx-ai-bridge/token").read_text("ascii").strip()
            envelope = dict(id=rid, token=token, op=op, params=params or {})
        except OSError:
            return error(rid, "TOKEN_MISSING", "无法读取本机令牌", "用同一个 Windows 用户运行 install.ps1")
        if control:
            result = await self._send(rid, envelope, deadline)
            if result["ok"] and op != "sys.ping":
                try:
                    validate_status(result["data"], (params or {}).get("request_id"))
                except ValueError:
                    return error(rid, "BAD_RESPONSE", "原始请求状态或 ID 异常", "核对模型和请求 ID，禁止重发写操作")
            return result
        try:
            await asyncio.wait_for(self.lock.acquire(), deadline - monotonic())
        except TimeoutError:
            return error(rid, 'BRIDGE_BUSY', '本地队列等待超时，请求未发送', '核对当前工作件后再操作')
        try:
            result = await self._send(rid, envelope, deadline)
            if not result["ok"] and result["error"]["code"] in UNCERTAIN:
                lookup = await self.call("sys.request_status", {"request_id": rid}, timeout=TIMEOUTS['recovery'])
                result["recovery"] = lookup.get("data", {"state": "unknown"})
            return result
        finally:
            self.lock.release()

    async def _send(self, rid, envelope, deadline):
        if DEADLINE.get() is not None:
            envelope["budget_ms"] = max(1, int((deadline - monotonic()) * 1000))
        try:
            wire = json.dumps(envelope, allow_nan=False, ensure_ascii=False).encode("utf-8") + b"\n"
        except (ValueError, TypeError, RecursionError):
            return error(rid, "BAD_REQUEST", "无效的 JSON 数值", "检查数值类型与范围")
        if len(wire) > LIMIT:
            return error(rid, "TOO_LARGE", "请求超过 256 KiB", "减少步骤数")
        try:
            reader, writer = await asyncio.wait_for(
                asyncio.open_connection("127.0.0.1", self.port, limit=MAX_REPLY), min(TIMEOUTS['connect'], deadline - monotonic()))
        except TimeoutError:
            return error(rid, 'BRIDGE_BUSY', '连接预算已用尽，请求未发送', '核对当前工作件后再操作')
        except OSError:
            return error(rid, "BRIDGE_DOWN", "无法连接 NX Bridge", "运行 start-nx.ps1，检查端口和启动日志")
        hint = "状态未确认。用 request_status 查询此 id，检查工作部件，禁止自动重复写入"
        try:
            if deadline <= monotonic():
                return error(rid, 'BRIDGE_BUSY', '本次预算已用尽，请求未发送', '检查当前工作件')
            async with asyncio.timeout(deadline - monotonic()):
                writer.write(wire)
                await writer.drain()
                line = await reader.readline()
                if not line.endswith(b"\n"):
                    return error(rid, "DISCONNECTED", "响应不完整", hint)
                reply = json.loads(line.decode("utf-8"))
                if not isinstance(reply, dict) or type(reply.get("ok")) is not bool:
                    raise ValueError()
                if reply.get("id") != rid:
                    return error(rid, "ID_MISMATCH", "响应 id 不符", hint)
                if not isinstance(reply.get("data" if reply["ok"] else "error"), dict):
                    raise ValueError()
                if not reply["ok"] and not isinstance(reply["error"].get("code"), str):
                    raise ValueError()
                return reply
        except TimeoutError:
            return error(rid, "TIMEOUT", "NX 请求超时", hint)
        except OSError:
            return error(rid, "DISCONNECTED", "连接断开", hint)
        except (ValueError, RecursionError):
            return error(rid, "BAD_RESPONSE", "响应格式或长度异常", hint)
        finally:
            writer.close()


def validate_status(data, rid):
    state = data.get("state")
    result = data.get("result")
    if state == "completed":
        if (not isinstance(result, dict) or result.get("id") != rid or type(result.get("ok")) is not bool
                or not isinstance(result.get("data" if result["ok"] else "error"), dict)
                or (not result["ok"] and not isinstance(result["error"].get("code"), str))):
            raise ValueError("invalid original result")
    elif state not in ("queued", "running", "unknown") or result is not None:
        raise ValueError("invalid request status")
