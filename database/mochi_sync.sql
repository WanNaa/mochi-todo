begin;

create schema if not exists mochi_private;
revoke all on schema mochi_private from public, anon, authenticated;

create table if not exists mochi_private.tasks (
    owner_id uuid not null,
    task_id uuid not null,
    revision text not null default replace(gen_random_uuid()::text, '-', ''),
    body jsonb,
    added_at timestamptz not null default clock_timestamp(),
    primary key (owner_id, task_id)
);

alter table mochi_private.tasks enable row level security;
revoke all on mochi_private.tasks from public, anon, authenticated;

create or replace function public.mochi_sync_v1(edits jsonb)
returns jsonb
language plpgsql
security definer
set search_path = ''
as $$
declare
    account uuid := auth.uid();
    edit jsonb;
    item_id uuid;
    expected text;
    incoming jsonb;
    current_body jsonb;
    current_revision text;
    conflicts jsonb := '[]'::jsonb;
    next_id uuid;
    next_date date;
    anchor date;
    completed date;
    repeat_kind text;
    step integer;
    repeat_days integer;
    next_subtasks jsonb;
    result jsonb;
begin
    if account is null then
        raise exception 'Authentication required' using errcode = '42501';
    end if;
    if jsonb_typeof(edits) is distinct from 'array' or jsonb_array_length(edits) > 100
            or octet_length(edits::text) > 4000000 then
        raise exception 'Invalid sync batch' using errcode = '22023';
    end if;

    -- Serialize changes to each account, including competing inserts for the same task.
    perform pg_advisory_xact_lock(hashtextextended(account::text, 18436));

    for edit in select value from jsonb_array_elements(edits)
    loop
        item_id := (edit->>'Id')::uuid;
        expected := edit->>'Base';
        incoming := nullif(edit->'Task', 'null'::jsonb);

        if item_id is null or (expected is not null and expected !~ '^[0-9a-f]{32}$') then
            raise exception 'Invalid task id or revision' using errcode = '22023';
        end if;
        if incoming is not null and (
            jsonb_typeof(incoming) is distinct from 'object'
            or (incoming->>'Id')::uuid is distinct from item_id
            or length(btrim(coalesce(incoming->>'Text', ''))) not between 1 and 200
            or jsonb_typeof(incoming->'Done') is distinct from 'boolean'
            or jsonb_typeof(incoming->'Subtasks') is distinct from 'array'
            or jsonb_array_length(incoming->'Subtasks') > 500
            or length(coalesce(incoming->>'Note', '')) > 30000
            or length(coalesce(incoming->>'Reference', '')) > 4096) then
            raise exception 'Invalid task contents' using errcode = '22023';
        end if;

        select t.body, t.revision into current_body, current_revision
          from mochi_private.tasks t
         where t.owner_id = account and t.task_id = item_id;

        if incoming is not null and incoming->>'GeneratedNextId' is null
                and current_body->>'GeneratedNextId' is not null then
            incoming := jsonb_set(incoming, '{GeneratedNextId}', current_body->'GeneratedNextId');
        end if;

        -- Android can omit optional null-valued fields, and retries can follow a lost response.
        if jsonb_strip_nulls(incoming) is not distinct from jsonb_strip_nulls(current_body) then
            continue;
        end if;
        if expected is distinct from current_revision then
            conflicts := conflicts || jsonb_build_array(item_id);
            continue;
        end if;

        repeat_kind := incoming->>'RepeatKind';
        if repeat_kind in ('daily','weekdays','weekly','monthly','custom')
                and (current_body is not null or edit->>'GenerateNext' = 'true')
                and incoming->>'Done' = 'true' and current_body->>'Done' is distinct from 'true'
                and incoming->>'GeneratedNextId' is null then
            completed := coalesce(left(incoming->>'CompletedAt', 10)::date, current_date);
            anchor := coalesce((incoming->>'PlannedDate')::date, completed);
            if extract(year from anchor) not between 1 and 9998
                    or extract(year from completed) not between 1 and 9998 then
                raise exception 'Invalid recurring date' using errcode = '22023';
            end if;
            repeat_days := case repeat_kind when 'weekly' then 7 when 'custom' then
                greatest(1, least(365, coalesce((incoming->>'RepeatEveryDays')::integer, 1))) else 1 end;
            step := greatest(anchor, completed) - anchor;
            if repeat_kind = 'monthly' then
                step := (extract(year from completed)::integer - extract(year from anchor)::integer) * 12 +
                    extract(month from completed)::integer - extract(month from anchor)::integer;
                step := greatest(1, step);
                next_date := (anchor + make_interval(months => step))::date;
                if next_date <= greatest(anchor, completed) then
                    next_date := (anchor + make_interval(months => step + 1))::date;
                end if;
            else
                next_date := anchor + (step / repeat_days + 1) * repeat_days;
                if repeat_kind = 'weekdays' then
                    while extract(isodow from next_date) > 5 loop
                        next_date := next_date + 1;
                    end loop;
                end if;
            end if;

            next_id := gen_random_uuid();
            select coalesce(jsonb_agg(jsonb_build_object('Id', gen_random_uuid(),
                'Text', sub.value->>'Text', 'Done', false) order by sub.position), '[]'::jsonb)
              into next_subtasks
              from jsonb_array_elements(incoming->'Subtasks') with ordinality sub(value, position);
            insert into mochi_private.tasks(owner_id, task_id, body)
            values(account, next_id, jsonb_build_object(
                'Id', next_id, 'Text', incoming->>'Text', 'Done', false,
                'CreatedAt', now(), 'PlannedDate', next_date, 'RepeatKind', repeat_kind,
                'RepeatEveryDays', coalesce((incoming->>'RepeatEveryDays')::integer, 1),
                'Subtasks', next_subtasks, 'Note', coalesce(incoming->>'Note', ''),
                'Reference', coalesce(incoming->>'Reference', '')));
            incoming := jsonb_set(incoming, '{GeneratedNextId}', to_jsonb(next_id));
        end if;

        insert into mochi_private.tasks(owner_id, task_id, body)
        values (account, item_id, incoming)
        on conflict (owner_id, task_id) do update
        set body = excluded.body, revision = excluded.revision;
    end loop;

    select jsonb_build_object(
        'Tasks', coalesce(jsonb_agg(jsonb_build_object('Tag', t.revision, 'Task', t.body)
            order by t.added_at desc, t.task_id) filter (where t.body is not null), '[]'::jsonb),
        'Deleted', coalesce(jsonb_agg(jsonb_build_object('Id', t.task_id, 'Tag', t.revision))
            filter (where t.body is null), '[]'::jsonb),
        'Conflicts', conflicts)
    into result
    from mochi_private.tasks t where t.owner_id = account;
    return result;
end;
$$;

revoke all on function public.mochi_sync_v1(jsonb) from public, anon, authenticated;
grant execute on function public.mochi_sync_v1(jsonb) to authenticated;
notify pgrst, 'reload schema';
commit;
