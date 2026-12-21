"""Three round-stock model plans in a dedicated graphical NX session."""
import asyncio
from math import pi
from pathlib import Path

from acceptance import Trial, session
from p1 import sample


def flange_pocket():
    spec = sample('flange', pockets=[dict(ref='pocket', x='left', y='bottom', length='x', width='head', depth='depth')])
    for key, value in [('left', -10), ('bottom', -6)]:
        spec['dimensions'][key] = dict(value=value, source='explicit', confidence=1, evidence=key)
    return spec, (50000*pi - 20*12*8, [-50, -50, 0], [50, 50, 20])


def flange_slot():
    spec = sample('flange', slots=[dict(ref='slot', x='zero', y='zero', length='y', width='depth', depth='h')])
    return spec, (50000*pi - (22*8 + 16*pi)*20, [-50, -50, 0], [50, 50, 20])


def shaft_rib():
    spec = sample('shaft', ribs=[dict(ref='rib', x='left', y='bottom', length='x', width='n', depth='depth')])
    spec['stock']['diameter'] = 'w'
    for key, value in [('left', -10), ('bottom', -2)]:
        spec['dimensions'][key] = dict(value=value, source='explicit', confidence=1, evidence=key)
    return spec, (18000*pi + 20*4*8, [-30, -30, 0], [30, 30, 28])


CASES = (flange_pocket, flange_slot, shaft_rib)


def check_geometry(measures, expected, *, step=False):
    volume, lo, hi = expected
    props, box = measures['mass_props'], measures['bbox']
    assert measures['healthy'] and not measures['update_errors'] and props['solid_count'] == 1
    actual = (props['volume_mm3'], box['min'], box['max'])
    assert abs(actual[0]-volume) <= (.1 if step else max(.01, volume*1e-7)), (actual, expected)
    for point, target in [(actual[1], lo), (actual[2], hi)]:
        assert len(point) == len(target) == 3
        assert all(abs(a-b) <= .001 for a, b in zip(point, target)), (actual, expected)
    return actual


async def exercise(s, case):
    t = Trial(s)
    print(case.__name__, t.log, flush=True)
    c = t.call
    spec, expected = case()
    await t.start()
    assert (await c('validate_model_spec', spec=spec))['valid']
    plan = await c('create_model_plan', spec=spec)
    preview = await c('preview_model_plan', spec=spec)
    assert preview['rollback'] == 'succeeded' and preview['committed'] is False
    assert preview['plan']['ops'] == plan['ops']
    check_geometry(preview['projected'], expected)
    assert not (await c('list_bodies'))['bodies']
    result = await c('apply_model_plan', spec=spec, preview_id=preview['preview_id'])
    assert result['committed'] and result['comparison']['matches']
    check_geometry(result['model']['measures'], expected)
    assert Path(result['screenshot']['path']).read_bytes().startswith(b'\x89PNG\r\n\x1a\n')

    async def measure():
        return dict(await c('check_update_status'), bbox=await c('bbox'), mass_props=await c('mass_props'))

    part, stp, back = t.prefix+'.prt', t.prefix+'.stp', t.prefix+'_back.prt'
    await c('save_as', filename=part)
    reopened = await c('reopen_part', filename=part)
    assert Path(reopened['part']['path']).name == part
    assert (await c('compare_model_to_spec', spec=spec))['matches']
    native = check_geometry(await measure(), expected)
    exported = await c('export_step', filename=stp)
    content = Path(exported['path']).read_bytes()
    assert all(marker in content for marker in (b'ISO-10303-21;', b'MANIFOLD_SOLID_BREP', b'END-ISO-10303-21;'))
    await c('import_step', source=stp, filename=back)
    status = await c('nx_status')
    if Path(status['part']['path']).name != back:
        await c('open_part', filename=back)
        status = await c('nx_status')
    assert Path(status['part']['path']).name == back
    imported = await measure()
    check_geometry(imported, expected, step=True)
    returned = check_geometry(imported, native, step=True)
    print('PASS', case.__name__, 'native', native, 'STEP', returned, flush=True)


async def run():
    async with session() as s:
        for case in CASES:
            await exercise(s, case)


if __name__ == '__main__':
    asyncio.run(run())
