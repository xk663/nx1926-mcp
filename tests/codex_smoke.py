"""Exercise the installed Codex app-server using a disposable CODEX_HOME, no model turn."""
import asyncio
import json
import os
from pathlib import Path
import shutil
import tempfile

ROOT = Path(__file__).resolve().parents[1]


async def main():
    with tempfile.TemporaryDirectory(prefix="nx-host-",dir=ROOT/"build") as home:
        config=(ROOT/"build/codex.toml").read_text('utf8')
        if os.getenv('NX_TOOL_MODE') == 'compact':
            config=config.replace('NX_TOOL_MODE = "full"','NX_TOOL_MODE = "compact"')
        (Path(home)/"config.toml").write_text(config, encoding='utf8')
        proc=await asyncio.create_subprocess_exec(
            shutil.which("codex.exe") or "codex","app-server",
            env={**os.environ,"CODEX_HOME":home},cwd=ROOT,
            stdin=asyncio.subprocess.PIPE,stdout=asyncio.subprocess.PIPE,
            limit=8_388_608)

        async def rpc(i,method,**params):
            msg=dict(jsonrpc="2.0",method=method,params=params)
            if i is not None:
                msg["id"]=i
            proc.stdin.write((json.dumps(msg)+"\n").encode())
            await proc.stdin.drain()
            while i is not None:
                line=await asyncio.wait_for(proc.stdout.readline(),40)
                if not line:
                    raise RuntimeError("Codex app-server disconnected")
                item=json.loads(line)
                if item.get("id")==i:
                    if "error" in item:
                        raise RuntimeError(item["error"])
                    return item["result"]

        try:
            await rpc(1,"initialize",clientInfo=dict(name="nx_smoke",version="1.0.0"),
                      capabilities=dict(experimentalApi=True))
            await rpc(None,"initialized")
            info=await rpc(2,"thread/start",ephemeral=True,cwd=str(ROOT))
            tid=info["thread"]["id"]
            found=await rpc(3,"mcpServerStatus/list",threadId=tid,serverName="nx1926")
            server=next(s for s in found["data"] if s["name"]=="nx1926")
            print("Codex tool count",len(server["tools"]))
            if 'nx_find' in server['tools']:
                assert set(server['tools']) == {'nx_status','request_status','cancel_request','nx_find','nx_call'}
                async def compact(i, tool, **args):
                    reply=await rpc(i,'mcpServer/tool/call',threadId=tid,server='nx1926',tool=tool,arguments=args)
                    assert not reply.get('isError'),reply['content'][0]['text']
                    return json.loads(reply['content'][0]['text'])
                info=await compact(4,'nx_status')
                assert info['ok'] and info['data']['release']==1926 and info['data']['tool_count']>=180
                spec=await compact(5,'nx_find',query='list_parts')
                assert spec['inputSchema']['additionalProperties'] is False
                parts=await compact(6,'nx_call',name='list_parts',arguments={})
                assert parts['ok'] and isinstance(parts['data']['parts'],list)
                print('PASS compact host discovery, lookup and NX read',info['data']['session'])
                return
            assert {"nx_status","get_sheet_layout","fill_title_block","fit_base_view",
                    "insert_title_table","set_dimension_tolerance","add_geometric_tolerance",
                    "add_composite_geometric_tolerance","add_datum_symbol","add_surface_finish","list_drafting_symbols"}<=set(server["tools"])
            schema=server["tools"]["add_composite_geometric_tolerance"]["inputSchema"]
            assert schema["properties"]["segments"]["maxItems"]==128
            assert all(k in json.dumps(schema) for k in ("material_modifier","datum_modifiers","MMC","LMC","RFS"))
            status=await rpc(4,"mcpServer/tool/call",threadId=tid,server="nx1926",tool="nx_status",arguments={})
            data=json.loads(status["content"][0]["text"])
            assert data["ok"] and data["data"]["release"]==1926, data
            registered=set(data["data"]["tools"])-{"sys.status"}
            assert registered|set(data['data'].get('mcp_local_tools', []))|{"nx_status","request_status","cancel_request"}==set(server["tools"])
            print("PASS Codex -> MCP -> NX",data["data"]["release"],data["data"]["session"])
        finally:
            proc.stdin.close()
            try:
                await asyncio.wait_for(proc.wait(),5)
            except TimeoutError:
                proc.terminate()
                await proc.wait()


if __name__=="__main__":
    asyncio.run(main())
