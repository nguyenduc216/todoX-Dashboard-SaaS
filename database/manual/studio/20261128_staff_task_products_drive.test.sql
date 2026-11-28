do $$
declare
    v_task uuid;
begin
    select id into v_task from studio.staff_tasks limit 1;
    if v_task is null then return; end if;
    insert into studio.staff_task_products (id, task_id, video_url, sort_order)
    values (gen_random_uuid(), v_task, 'https://drive.google.com/file/d/1AbCdEfGhIjKlMnOp_q-r/view', 900);
    insert into studio.staff_task_products (id, task_id, video_url, sort_order)
    values (gen_random_uuid(), v_task, 'https://drive.google.com/drive/folders/1AbCdEfGhIjKlMnOp_q-r', 901);
    delete from studio.staff_task_products where task_id = v_task and sort_order in (900, 901) and video_url like 'https://drive.google.com/%';
    begin
        insert into studio.staff_task_products (id, task_id, video_url) values (gen_random_uuid(), v_task, 'https://evil.example/a.mp4');
        raise exception 'outside links must still be refused';
    exception when check_violation then null;
    end;
    begin
        insert into studio.staff_task_products (id, task_id, video_url) values (gen_random_uuid(), v_task, 'https://drive.google.com/file/d/abc/view?x=<script>');
        raise exception 'non-canonical Drive links must be refused';
    exception when check_violation then null;
    end;
end $$;
