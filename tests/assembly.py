"""NX positioning regression on independent, saved prototypes and a new assembly."""
import asyncio
from acceptance import session, Trial, BLOCK, HOLE

async def run():
    async with session() as s:
        t=Trial(s);c=t.call
        print(t.log,flush=True)
        await t.start()
        filename=lambda id: t.prefix+'_'+id+'.prt'
        await c('create_block',**BLOCK);await c('create_hole',**HOLE)
        await c('save_as',filename=filename('base'))
        await c('new_part',filename=filename('tmp2'))
        await c('create_block',ref='block',origin=[0,0,0],size=[20,15,25])
        await c('save_as',filename=filename('bracket'))
        await c('new_part',filename=filename('tmp3'))
        await c('create_cylinder',ref='shaft',origin=[0,0,0],diameter=18,height=30)
        await c('save_as',filename=filename('pin'))
        await c('new_part',filename=filename('tmp4'))
        for item,p in [('base',[0,0,0]),('bracket',[5,5,25]),('pin',[55,35,0])]:
            await c('add_component',filename=filename(item),ref=item,origin=p)
        await c('add_constraint',ref='base',kind='fix')
        await c('analyze_degrees_of_freedom')
        assert len((await c('create_bom'))['rows'])==3
        gap=await c('check_clearance',first='base',second='bracket');assert abs(gap['distance_mm']-5)<.001
        rotated=(await c('transform_component',ref='bracket',translation=[1,0,0],angle_deg=90))['detail']
        assert all(abs(i-j)<.001 for i,j in zip(rotated['component']['position'],[-4,5,25]))
        await c('transform_component',ref='bracket',translation=[0,1,0],angle_deg=-90)
        async def relation(ref,kind,a,b,normal,other,offset=0,failure=None,angle=0):
            faces=(await c('query_geometry',kind='occurrence_face'))['entities']
            def face(comp,n):
                hits=[f for f in faces if f['legacy_ref']==comp and (f['geometric_type']=='Cylindrical' if n is None else f['normal'] and all(abs(i-j)<.0001 for i,j in zip(f['normal'],n)))]
                assert len(hits)==1,(comp,n,len(hits))
                return hits[0]['ref']
            return await c('add_assembly_constraint',ref=ref,kind=kind,component_a=a,component_b=b,entity_a=face(a,normal),entity_b=face(b,other),offset_mm=offset,angle_deg=angle,direction='opposite' if kind=='tangent' else 'infer',reference_coordinate_system='assembly',failure=failure)
        z=[0,0,1];nz=[0,0,-1];nx=[-1,0,0];ny=[0,-1,0]
        await relation('flat','mate','base','bracket',z,nz)
        await relation('side','align','base','bracket',nx,nx)
        await relation('gap','distance','base','bracket',ny,ny,6)
        hole,=(await c('query_geometry',kind='occurrence_hole'))['entities']
        pin=next(e for e in (await c('query_geometry',kind='occurrence_face'))['entities'] if e['legacy_ref']=='pin' and e['geometric_type']=='Cylindrical')
        args=dict(ref='coax',kind='concentric',component_a='base',component_b='pin',entity_a=hole['ref'],entity_b=pin['ref'],
                  offset_mm=0,angle_deg=0,direction='infer',reference_coordinate_system='assembly')
        assert (await c('add_assembly_constraint',**dict(args,kind='mate'),failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        assert (await c('add_assembly_constraint',**dict(args,entity_b=hole['ref']),failure='REFERENCE_STALE'))['rollback']=='succeeded'
        await c('add_assembly_constraint',**args);coax=t.id
        pos=next(x['position'] for x in (await c('list_components'))['components'] if x['ref']=='pin')
        assert all(abs(x-y)<1e-6 for x,y in zip(pos[:2],hole['world_point'][:2]))
        await c('undo',request_id=coax)
        assert next(x['position'] for x in (await c('list_components'))['components'] if x['ref']=='pin')==[55,35,0]
        await c('add_assembly_constraint',**args)
        await relation('end','align','base','pin',nz,nz)
        dof={item['component']:item for item in (await c('analyze_degrees_of_freedom'))['components']}
        assert dof['bracket']['status']==dof['base']['status']=='fully_constrained'
        assert dof['pin']['translation']==0 and dof['pin']['rotation']==1
        assert abs((await c('check_clearance',first='base',second='pin'))['distance_mm']-1)<.001
        before=await c('list_components')
        failed=await relation('bad','distance','base','bracket',ny,ny,12,'CONSTRAINT_CONFLICT')
        assert failed['rollback']=='succeeded' and before==await c('list_components')
        await c('suppress_assembly_constraint',ref='gap',suppressed=True)
        await c('suppress_assembly_constraint',ref='gap',suppressed=False)
        await c('delete_assembly_constraint',ref='gap')
        await relation('gap2','distance','base','bracket',ny,ny,6)
        await c('solve_assembly');await c('analyze_constraint_conflicts')
        await c('save_as',filename=filename('asm'));await c('reopen_part',filename=filename('asm'))
        assert not (await c('analyze_constraint_conflicts'))['conflicts']
        await c('new_part',filename=filename('parent'))
        await c('add_component',filename=filename('asm'),ref='sub',origin=[0,0,0])
        await c('add_component',filename=filename('pin'),ref='extra',origin=[100,100,100])
        assert len((await c('query_geometry',kind='component_occurrence'))['entities'])==5
        assert sorted(r['quantity'] for r in (await c('create_bom'))['rows'])==[1,1,2]
        await c('replace_component',ref='extra',filename=filename('bracket'))
        await c('set_work',filename=filename('base'))
        await c('set_expression',name='bore_d',value=22)
        await c('set_work',filename=filename('asm'))
        await c('solve_assembly')
        assert abs((await c('check_clearance',first='base',second='pin'))['distance_mm']-2)<.001
        for kind,normal in [('parallel',nz),('perpendicular',nx),('coincident',nz),('angle',nx)]:
            await c('new_part',filename=filename(kind))
            for item,p in [('base',[0,0,0]),('bracket',[5,5,25])]:
                await c('add_component',filename=filename(item),ref=item,origin=p)
            await c('add_constraint',ref='base',kind='fix')
            await relation('trial',kind,'base','bracket',z,normal,angle=90 if kind=='angle' else 0)
        await c('new_part',filename=filename('tangent'))
        await c('add_component',filename=filename('base'),ref='base',origin=[0,0,0])
        await c('add_component',filename=filename('pin'),ref='pin',origin=[-15,30,0])
        await c('add_constraint',ref='base',kind='fix')
        assert abs((await c('check_clearance',first='base',second='pin'))['distance_mm']-6)<.001
        await relation('touch','tangent','base','pin',nx,None)
        gap=await c('check_clearance',first='base',second='pin')
        assert gap['distance_mm']<.001 and gap['uf_interference']==3 and gap['external_contact'] and abs(gap['axis_overlap_mm'][0])<1e-7
        pin=next(x for x in (await c('list_components'))['components'] if x['ref']=='pin')
        assert abs(pin['position'][0]+9)<.001
        await c('save_as',filename=filename('touch'));await c('reopen_part',filename=filename('touch'))
        await c('solve_assembly')
        gap=await c('check_clearance',first='base',second='pin')
        assert gap['distance_mm']<.001 and gap['uf_interference']==3 and gap['external_contact'] and abs(gap['axis_overlap_mm'][0])<1e-7

if __name__=='__main__': asyncio.run(run())
