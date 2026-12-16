do $$
begin
    if not exists (
        select 1 from information_schema.columns
        where table_schema = 'landing' and table_name = 'video_samples'
          and column_name = 'auto_fullscreen' and is_nullable = 'NO' and data_type = 'boolean'
          and column_default = 'true'
    ) then
        raise exception 'landing.video_samples.auto_fullscreen is missing or has the wrong default';
    end if;
end $$;
