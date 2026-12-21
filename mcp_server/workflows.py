"""Authenticated workflow checkpoints and explicit changes of work part."""
import hashlib
import hmac
import json
import os
from pathlib import Path
import re
import stat
import time
import uuid

if __package__:
    from .nx_client import error, UNCERTAIN, TIMEOUTS
else:
    from nx_client import error, UNCERTAIN, TIMEOUTS

WORKFLOW_TOOLS = ("preview_workflow", "execute_workflow", "get_workflow_status", "resume_workflow",
                  "cancel_workflow", "collect_workflow_evidence", "rebind_workflow")
EXPORTS = {'screenshot':'.png','export_pdf':'.pdf','export_step':'.stp'}
READS = {"measure_entity", "collect_model_evidence", *EXPORTS}
PART_STEPS = {'new_part','set_work','save_as'}
CHANGED = "WORKFLOW_CONTEXT_CHANGED"


class Stop(Exception):
    def __init__(self, code, message, hint="检查当前 NX 状态及已完成步骤，重新规划"):
        self.detail = dict(code=code, message=message, hint=hint)


class Journal:
    """Immutable authenticated records. Exclusive create arbitrates multiple stdio hosts."""
    def __init__(self, wid, client):
        if not re.fullmatch('[a-f0-9]{32}', wid):
            raise Stop("BAD_REQUEST", "无效任务 ID")
        self.wid = wid
        self.root = Path(os.environ['LOCALAPPDATA']) / 'nx-ai-bridge' / 'parts'
        secret = client.token or (Path(os.environ['APPDATA']) / 'nx-ai-bridge/token').read_text('ascii').strip()
        self.key = hmac.digest(secret.encode('ascii'), b'nx-workflow-v1', 'sha256')

    def path(self, suffix):
        path = self.root / f'wf_{self.wid}_{suffix}.json'
        for p in path.parents:
            if getattr(p.lstat(), 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT or p.is_symlink():
                raise Stop('PATH_DENIED', '工作流目录包含重解析点')
        try:
            info = path.lstat()
        except FileNotFoundError:
            return path
        if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_size > 5*1024*1024
                or getattr(info, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
            raise Stop('PATH_DENIED', '工作流文件异常')
        return path

    def sign(self, path, payload):
        return hmac.new(self.key, path.name.encode()+b'\0'+payload, hashlib.sha256).hexdigest().encode()

    def put(self, suffix, record):
        path = self.path(suffix)
        payload = json.dumps(record, allow_nan=False, ensure_ascii=False, separators=(',', ':')).encode()
        line = json.dumps(dict(mac=self.sign(path, payload).decode(),record=record), ensure_ascii=False, separators=(',', ':')).encode()
        if len(line) > 5*1024*1024:
            raise Stop('RESULT_TOO_LARGE', '工作流记录超过限制')
        with path.open('xb') as f:
            f.write(line)
            f.flush()
            os.fsync(f.fileno())

    def get(self, suffix):
        path = self.path(suffix)
        try:
            raw = path.read_bytes()
        except FileNotFoundError:
            return None
        envelope = json.loads(raw)
        payload = json.dumps(envelope['record'], allow_nan=False, ensure_ascii=False, separators=(',', ':')).encode()
        if not hmac.compare_digest(str(envelope['mac']).encode(), self.sign(path, payload)):
            raise Stop('WORKFLOW_RECORD_INVALID', '工作流记录损坏、写入未完成或令牌已更换', '核实原请求与 NX 模型，禁止重放')
        return envelope['record']


class Workflows:
    def __init__(self, client, adapter):
        self.client = client
        self.adapter = adapter

    async def read(self, op, **args):
        r = await self.client.call(op, args, timeout=TIMEOUTS['read'])
        if not r['ok']:
            e = r['error']
            raise Stop(CHANGED if e['code']=='WORK_CHANGED' else e['code'], e['message'], e['hint'])
        return r['data']

    async def snapshot(self, work, session=None, expected_path=None, **guards):
        status = await self.read('sys.status')
        if status.get('work') != work or not status.get('part') or (session and session != status['session']):
            raise Stop(CHANGED, '工作部件或会话已改变')
        if expected_path and status['part']['path']!=expected_path:
            raise Stop(CHANGED, '打开的部件路径与另存记录不符')
        if 'collect_model_evidence' not in status.get('tools', []):
            raise Stop('CAPABILITY_UNAVAILABLE', '当前 Bridge 缺少检查点能力', '加载新版 NX Bridge')
        # One final, coherent read on NX UI thread guards against changes between these queries.
        await self.read('list_parts')
        for query in ('get_model_tree','get_expressions','list_bodies','list_sheets','list_components'):
            await self.read(query, work=work)
        current = await self.read('collect_model_evidence', work=work, **guards)
        if current['work']!=work or current['session'] != status['session'] or current['part']['path'] != status['part']['path']:
            raise Stop(CHANGED, '读取时上下文已改变')
        return current

    @staticmethod
    def state(log, plan):
        steps = plan['steps']
        status = dict(workflow_id=log.wid, work=plan['work'], path=plan['path'], session=plan['session'],
                      checkpoint=plan['checkpoint'], stage='planned', count=len(steps), next_step=0,
                      request_ids=[], checkpoints=[plan['checkpoint']], created=[], rollback=None, failed_step=None,
                      parts_saved={}, part_history=[], bindings=[])
        results = []
        for i, step in enumerate(steps):
            # A new binding and an edit compete for the same exclusive slot. A stale
            # host cannot dispatch against the previous binding after a switch.
            status['binding_index']=0
            req = log.get(f'{i}_request')
            while req and 'binding' in req:
                binding=req['binding']
                status.update(binding)
                status['bindings'].append(binding)
                status['checkpoints'][-1]=binding['checkpoint']
                status['binding_index']+=1
                req=log.get(Workflows.slot(status))
            if not req:
                break
            status['request_ids'].append(req['request_id'])
            result = log.get(f'{i}_result')
            if not result:
                status.update(stage='pending', pending_id=req['request_id'])
                break
            if result['id'] != req['request_id']:
                raise Stop('WORKFLOW_RECORD_INVALID', '请求 ID 与结果不一致')
            results.append(result)
            if not result['ok']:
                err = result['error']
                status.update(stage='cancelled' if err['code']=='CANCELLED' else 'failed', failed_step=i,
                              rollback=err.get('rollback','not_started' if err['code']==CHANGED else 'unconfirmed'), failure=err)
                break
            data = result['data']
            if step['op'] in PART_STEPS:
                status.update(work=data['work'],path=data['path'],session=data['session'])
                status['part_history'].append(dict(step=i,op=step['op'],work=data['work'],path=data['path']))
                if step['op']=='save_as':
                    status['parts_saved'][step['params']['filename'].casefold()]=data['saved_hash']
            if step['op'] not in READS:
                status['checkpoint'] = data['checkpoint']
                status['created'].extend(data['created_entities'])
                if step['op']=='create_sheet':
                    status['created'].append(dict(kind='sheet', ref=step['params']['sheet']))
            status['checkpoints'].append(status['checkpoint'])
            status.update(next_step=i+1, stage='completed' if i+1==len(steps) else 'paused')
        if log.get('cancel'):
            status['cancel_requested'] = True
            if status['stage'] in ('planned','paused'):
                status['stage'] = 'cancelled'
        return status, results

    @staticmethod
    def saved_boundary(steps, results, status):
        # Only completed read/export steps may follow the most recent work transition.
        # Never skip a pending request or an edit, even if it appears to be a no-op.
        if status['stage']!='paused' or len(results)!=status['next_step']:
            raise Stop('WORKFLOW_STATE','只允许重新绑定已经暂停的任务')
        i=len(results)-1
        while i>=0 and steps[i]['op'] in READS:
            i-=1
        if i<0 or steps[i]['op'] not in ('save_as','set_work'):
            raise Stop('WORKFLOW_STATE','暂停点之前需要独立部件另存或切换，之后仅允许测量、采证和导出')
        transition=results[i]['data']
        if steps[i]['op']=='set_work':
            name=steps[i]['params']['filename'].casefold()
            i=next((k for k in reversed(range(i)) if steps[k]['op']=='save_as' and
                    steps[k]['params']['filename'].casefold()==name),-1)
        if i<0 or not results[i]['data'].get('portable'):
            raise Stop('WORKFLOW_STATE','未找到可独立重开的另存记录')
        saved=results[i]['data']
        if saved['path']!=status['path'] or any(transition[k]!=saved[k] for k in ('path','saved_hash','model_digest')):
            raise Stop(CHANGED,'切换时的文件或模型与另存记录不一致')
        return saved

    @staticmethod
    def slot(status):
        n=status['binding_index']
        return f"{status['next_step']}_request"+(f'_{n}' if n else '')

    async def call(self, name, args):
        rid = uuid.uuid4().hex
        wid = args.get('workflow_id', uuid.uuid4().hex)
        try:
            data = await self.run(name, args, Journal(wid, self.client))
            return dict(id=rid, ok=True, data=data)
        except FileExistsError:
            detail = dict(code='WORKFLOW_BUSY', message='已有宿主执行或提交该步', hint='查询任务状态，禁止重发')
        except Stop as exc:
            detail = exc.detail
        except (OSError, KeyError, TypeError, ValueError, RecursionError):
            detail = dict(code='WORKFLOW_RECORD_INVALID', message='无法安全保存或读取任务', hint='核查输出目录、磁盘和请求状态，禁止重放')
        return dict(id=rid, ok=False, error={**detail, 'workflow_id':wid})

    async def run(self, name, args, log):
        if name=='preview_workflow':
            used=set()
            saved=set()
            for step in args['steps']:
                if step['op'] not in PART_STEPS:
                    continue
                key=step['params']['filename'].casefold()
                if step['op']=='set_work':
                    if key not in saved:
                        raise Stop('BAD_REQUEST','只能切换到计划前序步骤已经另存的部件')
                elif key in used:
                    raise Stop('BAD_REQUEST','新建和另存必须使用不同的新文件名')
                else:
                    used.add(key)
                    if step['op']=='save_as':saved.add(key)
            guards={'new_files':sorted(used)} if used else {}
            context = await self.snapshot(args['work'],**guards)
            plan = dict(steps=args['steps'], work=args['work'], path=context['part']['path'],
                        session=context['session'], checkpoint=context['checkpoint'])
            log.put('plan', plan)
            return {**self.state(log, plan)[0], 'steps':plan['steps'], 'rollback_scope':'per_transaction', 'executed':False}
        plan = log.get('plan')
        if not plan:
            raise Stop('WORKFLOW_NOT_FOUND', '找不到任务', '请核对 workflow_id')
        # Always validate the persisted input against the current whitelist before dispatch.
        self.adapter.validate_python(plan['steps'])
        status, results = self.state(log, plan)
        if name=='get_workflow_status':
            if 'pending_id' in status:
                lookup=await self.read('sys.request_status',request_id=status['pending_id'])
                status['request_state']=lookup['state']
                if lookup['state']=='completed':
                    log.put(f"{status['next_step']}_result",lookup['result'])
                    status=self.state(log,plan)[0]
            return status
        if name=='cancel_workflow':
            if status['stage'] not in ('completed','failed','cancelled') and not status.get('cancel_requested'):
                log.put('cancel', True)
                status, _ = self.state(log, plan)
                if 'pending_id' in status:
                    status['cancellation'] = await self.read('sys.cancel', request_id=status['pending_id'])
            return status
        if name=='rebind_workflow':
            saved=self.saved_boundary(plan['steps'],results,status)
            live=await self.snapshot(args['work'],expected_path=status['path'],saved_hash=saved['saved_hash'])
            if (live['part']['path']!=status['path'] or live['model_digest']!=saved['model_digest'] or
                    live['saved_hash']!=saved['saved_hash'] or live['part']['modified']):
                raise Stop(CHANGED,'当前文件或模型读数与另存检查点不一致')
            if live['session']==status['session'] and live['work']==status['work']:
                raise Stop('WORKFLOW_STATE','仍在原上下文，请用 resume_workflow')
            log.put(self.slot(status),dict(binding=dict(work=live['work'],session=live['session'],checkpoint=live['checkpoint'])))
            return self.state(log,plan)[0]
        if 'pending_id' not in status and args.get('work',status['work']) != status['work']:
            raise Stop(CHANGED, '传入的 work 与计划不符')
        if name=='execute_workflow' and status['stage']!='planned':
            raise Stop('WORKFLOW_STATE', '仅能首次执行已预览的计划', '查询 get_workflow_status，暂停时用 resume_workflow')
        if name=='resume_workflow' and status['stage'] not in ('paused','pending'):
            raise Stop('WORKFLOW_STATE', '任务不在可恢复阶段')
        if 'pending_id' in status:
            lookup = await self.read('sys.request_status', request_id=status['pending_id'])
            if lookup['state']=='completed':
                log.put(f"{status['next_step']}_result", lookup['result'])
                status, results = self.state(log, plan)
            else:
                current=await self.read('sys.status')
                live=await self.snapshot(current['work']) if current.get('part') else {}
                raise Stop('WORKFLOW_PENDING', f"{status['pending_id']} {lookup['state']}，当前检查点 {live.get('checkpoint')}",
                           '查询原始请求和模型。未知结果禁止重发')
        live = await self.snapshot(status['work'], status['session'])
        if args.get('work',status['work'])!=status['work'] or live['checkpoint'] != status['checkpoint'] or live['part']['path'] != status['path']:
            raise Stop(CHANGED, '当前模型、部件列表、图纸或装配与检查点不一致')
        if name=='collect_workflow_evidence':
            return {**status, 'steps':plan['steps'], 'outputs':results, 'model':live}
        deadline = time.monotonic()+TIMEOUTS['workflow']
        for _ in range(args['max_steps']):
            if status['stage'] not in ('planned','paused') or time.monotonic()>=deadline:
                break
            i = status['next_step']
            step = plan['steps'][i]
            op = step['op']
            params = dict(step['params'],work=status['work'],expected_checkpoint=status['checkpoint'])
            if op=='set_work':
                params['saved_hash']=status['parts_saved'][params['filename'].casefold()]
            if op in EXPORTS:
                params['filename'] = 'wf_'+uuid.uuid4().hex+EXPORTS[op]
                if op=='screenshot':
                    params['view'] = 'current'
            request = uuid.uuid4().hex
            log.put(self.slot(status), dict(request_id=request, op=op, params=params))
            if log.get('cancel'):
                response = error(request, 'CANCELLED', '工作流已取消', '之前成功的步骤仍保留')
                response['error']['rollback'] = 'not_started'
            else:
                response = await self.client.call(op, params, timeout=max(1, deadline-time.monotonic()), request_id=request)
                if not response['ok'] and response['error']['code'] in UNCERTAIN:
                    recovered = response.get('recovery', {})
                    if recovered.get('state')!='completed':
                        raise Stop('WORKFLOW_PENDING', f"{request} {recovered.get('state','unknown')}", '查原请求，再调用 resume_workflow，禁止重发')
                    response = recovered['result']
            log.put(f'{i}_result', response)
            status, results = self.state(log, plan)
            if not response['ok']:
                break
        if status.get('failure'):
            e = status['failure']
            fault = Stop(e['code'], e['message'], e['hint'])
            fault.detail.update(status)
            raise fault
        return status
