begin;
create schema if not exists mochi_private;
revoke all on schema mochi_private from public,anon,authenticated;
create table if not exists mochi_private.library (
    owner_id uuid not null, item_key text collate "C" not null,
    version text collate "C" not null, payload jsonb, primary key(owner_id,item_key)
);
alter table mochi_private.library enable row level security;
revoke all on mochi_private.library from public,anon,authenticated;
create or replace function public.mochi_library_v1(packet jsonb)
returns jsonb language plpgsql security definer set search_path='' as $$
declare account uuid:=auth.uid(); r jsonb; v text; k text; reply jsonb;
begin
    if account is null then raise exception 'Sign in required' using errcode='42501'; end if;
    if jsonb_typeof(packet->'Rows') is distinct from 'array' or jsonb_typeof(packet->'Known') is distinct from 'object'
        or jsonb_array_length(packet->'Rows')>8 then raise exception 'Invalid library packet'; end if;
    for r in select value from jsonb_array_elements(packet->'Rows') loop
        k:=r->>'Key'; v:=r->>'Version';
        if k is null or v is null or k !~ '^(smart|image|quote|list)/[a-zA-Z0-9_-]{1,110}$'
            or v !~ '^[0-9]{13}_[a-f0-9]{32}$' or not(r?'Value') or jsonb_typeof(r->'Value') not in ('object','null')
            or octet_length((r->'Value')::text)>180000 then raise exception 'Invalid library record'; end if;
        insert into mochi_private.library as l(owner_id,item_key,version,payload) values(account,k,v,r->'Value')
        on conflict(owner_id,item_key) do update set version=excluded.version,payload=excluded.payload where excluded.version>l.version;
    end loop;
    select jsonb_build_object('Known',coalesce((select jsonb_object_agg(item_key,version) from mochi_private.library where owner_id=account),'{}'::jsonb),
        'Rows',coalesce((select jsonb_agg(jsonb_build_object('Key',item_key,'Version',version,'Value',payload) order by item_key)
        from (select item_key,version,payload from mochi_private.library where owner_id=account and
            version>coalesce(packet->'Known'->>item_key,'') collate "C" order by item_key limit 8) as batch),'[]'::jsonb)) into reply;
    return reply;
end; $$;
revoke all on function public.mochi_library_v1(jsonb) from public,anon;
grant execute on function public.mochi_library_v1(jsonb) to authenticated;
notify pgrst,'reload schema';
commit;
