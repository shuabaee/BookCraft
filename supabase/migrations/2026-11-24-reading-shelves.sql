-- =====================================================================
--  Reading shelves: Want to read / Reading / Finished
--  Run ONCE in Supabase: Dashboard -> SQL Editor -> New query -> Run.
--  Safe to run again. Books already marked as read become "finished".
-- =====================================================================

alter table public.reading_history
  add column if not exists status text not null default 'finished';

do $$
begin
  if not exists (select 1 from pg_constraint where conname = 'reading_history_status_check') then
    alter table public.reading_history
      add constraint reading_history_status_check check (status in ('want', 'reading', 'finished'));
  end if;
end $$;
