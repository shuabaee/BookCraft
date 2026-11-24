-- =====================================================================
--  BookCraft database setup
--  Run this ONCE in Supabase: Dashboard -> SQL Editor -> New query -> Run
-- =====================================================================

-- ---------- Tables ----------
create table if not exists public.profiles (
  id              uuid primary key references auth.users(id) on delete cascade,
  username        text not null unique check (char_length(username) between 3 and 24),
  favorite_genres text[] not null default '{}',
  created_at      timestamptz not null default now()
);

create table if not exists public.books (
  id             bigint generated always as identity primary key,
  title          text not null,
  author         text not null,
  genre          text not null,
  description    text,
  cover_url      text,
  isbn           text,
  published_year int,
  created_by     uuid default auth.uid() references public.profiles(id) on delete set null,
  created_at     timestamptz not null default now()
);
create index if not exists books_genre_idx  on public.books (genre);
create index if not exists books_author_idx on public.books (author);

create table if not exists public.reviews (
  id         bigint generated always as identity primary key,
  book_id    bigint not null references public.books(id) on delete cascade,
  user_id    uuid not null default auth.uid() references public.profiles(id) on delete cascade,
  rating     int not null check (rating between 1 and 5),
  comment    text check (char_length(comment) <= 2000),
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  unique (book_id, user_id)
);

create table if not exists public.reading_lists (
  id          bigint generated always as identity primary key,
  user_id     uuid not null default auth.uid() references public.profiles(id) on delete cascade,
  name        text not null check (char_length(name) between 1 and 60),
  description text,
  is_public   boolean not null default false,
  created_at  timestamptz not null default now()
);

create table if not exists public.reading_list_items (
  list_id  bigint not null references public.reading_lists(id) on delete cascade,
  book_id  bigint not null references public.books(id) on delete cascade,
  added_at timestamptz not null default now(),
  primary key (list_id, book_id)
);

create table if not exists public.reading_history (
  id      bigint generated always as identity primary key,
  user_id uuid not null default auth.uid() references public.profiles(id) on delete cascade,
  book_id bigint not null references public.books(id) on delete cascade,
  read_at timestamptz not null default now(),
  -- Shelf: want to read / reading / finished (see supabase/migrations/2026-11-24-reading-shelves.sql)
  status  text not null default 'finished' check (status in ('want', 'reading', 'finished')),
  unique (user_id, book_id)
);

create table if not exists public.search_history (
  id         bigint generated always as identity primary key,
  user_id    uuid not null default auth.uid() references public.profiles(id) on delete cascade,
  query      text not null check (char_length(query) between 1 and 200),
  created_at timestamptz not null default now()
);

-- ---------- Ratings view ----------
create or replace view public.book_stats with (security_invoker = on) as
select b.*,
       round(coalesce(avg(r.rating), 0), 2) as avg_rating,
       count(r.id)                          as rating_count
from public.books b
left join public.reviews r on r.book_id = b.id
group by b.id;

-- ---------- Auto-create a profile when someone signs up ----------
create or replace function public.handle_new_user()
returns trigger language plpgsql security definer set search_path = public as $$
declare
  base_name text;
  final_name text;
begin
  base_name := left(coalesce(nullif(trim(new.raw_user_meta_data->>'username'), ''),
                             split_part(new.email, '@', 1)), 20);
  if char_length(base_name) < 3 then base_name := base_name || 'player'; end if;
  final_name := base_name;
  while exists (select 1 from public.profiles where username = final_name) loop
    final_name := base_name || floor(random() * 10000)::int;
  end loop;
  insert into public.profiles (id, username) values (new.id, final_name);
  return new;
end; $$;

-- ---------- Log in with a username ----------
-- Supabase Auth signs in by email, but BookCraft users log in with username + password.
-- This returns the account's email ONLY when the password is correct, so knowing a username
-- never reveals anyone's email. (Supabase stores bcrypt hashes; pgcrypto's crypt() checks them.)
drop function if exists public.login_email(text);
create or replace function public.login_email(p_username text, p_password text)
returns text language plpgsql stable security definer set search_path = public, extensions as $$
declare
  v_email text;
  v_hash  text;
begin
  select u.email, u.encrypted_password into v_email, v_hash
  from public.profiles p
  join auth.users u on u.id = p.id
  where lower(p.username) = lower(trim(p_username))
  order by (p.username = trim(p_username)) desc
  limit 1;

  if v_hash is null or v_hash = '' or crypt(p_password, v_hash) <> v_hash then
    return null;
  end if;
  return v_email;
end; $$;
revoke all on function public.login_email(text, text) from public;
grant execute on function public.login_email(text, text) to anon, authenticated;

drop trigger if exists on_auth_user_created on auth.users;
create trigger on_auth_user_created
  after insert on auth.users
  for each row execute function public.handle_new_user();

-- ---------- Recommendations ----------
-- Scores every unread book using: books you read, how you rated, what you searched,
-- and your favourite genres. Guests (or brand new users) get the top-rated books.
create or replace function public.recommend_books(p_limit int default 12)
returns table (
  id bigint, title text, author text, genre text, description text, cover_url text,
  isbn text, published_year int, created_at timestamptz,
  avg_rating numeric, rating_count bigint, score numeric, reason text
)
language sql stable security definer set search_path = public as $$
  with me as (select auth.uid() as uid),
  read_books as (
    select h.book_id from reading_history h join me on h.user_id = me.uid
  ),
  rated as (
    select r.book_id, r.rating from reviews r join me on r.user_id = me.uid
  ),
  searched as (
    select distinct b.id as book_id
    from search_history s
    join me on s.user_id = me.uid
    join books b on b.title  ilike '%' || s.query || '%'
                 or b.author ilike '%' || s.query || '%'
                 or b.genre  ilike '%' || s.query || '%'
    where s.created_at > now() - interval '90 days'
  ),
  signals as (
    select b.genre, b.author, 3::numeric as gw, 2::numeric as aw
      from read_books rb join books b on b.id = rb.book_id
    union all
    select b.genre, b.author,
           case when r.rating >= 4 then 4 when r.rating <= 2 then -3 else 1 end,
           case when r.rating >= 4 then 3 when r.rating <= 2 then -2 else 0 end
      from rated r join books b on b.id = r.book_id
    union all
    select b.genre, b.author, 1, 1
      from searched s join books b on b.id = s.book_id
  ),
  genre_w  as (select s.genre,  sum(s.gw) as w from signals s group by s.genre),
  author_w as (select s.author, sum(s.aw) as w from signals s group by s.author),
  fav as (
    select distinct unnest(p.favorite_genres) as genre
    from profiles p join me on p.id = me.uid
  )
  select bs.id, bs.title, bs.author, bs.genre, bs.description, bs.cover_url,
         bs.isbn, bs.published_year, bs.created_at,
         bs.avg_rating, bs.rating_count,
         (coalesce(g.w, 0) + coalesce(a.w, 0)
           + case when f.genre is not null then 5 else 0 end
           + bs.avg_rating * 0.5)::numeric as score,
         case
           when f.genre is not null      then 'Your favorite genre: ' || bs.genre
           when coalesce(a.w, 0) > 0     then 'More from ' || bs.author
           when coalesce(g.w, 0) > 0     then 'Because you explore ' || bs.genre
           else 'Top rated on the server'
         end as reason
  from book_stats bs
  left join genre_w  g on g.genre  = bs.genre
  left join author_w a on a.author = bs.author
  left join fav      f on f.genre  = bs.genre
  where bs.id not in (select book_id from read_books union select book_id from rated)
  order by score desc, bs.rating_count desc, bs.title
  limit greatest(1, least(p_limit, 50));
$$;

-- ---------- Row Level Security ----------
alter table public.profiles           enable row level security;
alter table public.books              enable row level security;
alter table public.reviews            enable row level security;
alter table public.reading_lists      enable row level security;
alter table public.reading_list_items enable row level security;
alter table public.reading_history    enable row level security;
alter table public.search_history     enable row level security;

-- Profiles: everyone can see usernames, you edit your own
create policy "profiles readable"  on public.profiles for select using (true);
create policy "profiles edit own"  on public.profiles for update
  using ((select auth.uid()) = id) with check ((select auth.uid()) = id);

-- Books: everyone reads, logged-in users add, creators edit/delete
create policy "books readable"     on public.books for select using (true);
create policy "books insert"       on public.books for insert to authenticated
  with check ((select auth.uid()) = created_by);
create policy "books update own"   on public.books for update using ((select auth.uid()) = created_by);
create policy "books delete own"   on public.books for delete using ((select auth.uid()) = created_by);

-- Reviews: everyone reads, you manage your own
create policy "reviews readable"   on public.reviews for select using (true);
create policy "reviews insert own" on public.reviews for insert to authenticated
  with check ((select auth.uid()) = user_id);
create policy "reviews update own" on public.reviews for update
  using ((select auth.uid()) = user_id) with check ((select auth.uid()) = user_id);
create policy "reviews delete own" on public.reviews for delete using ((select auth.uid()) = user_id);

-- Reading lists: public ones visible to all, private only to owner
create policy "lists visible" on public.reading_lists for select
  using (is_public or (select auth.uid()) = user_id);
create policy "lists insert own" on public.reading_lists for insert to authenticated
  with check ((select auth.uid()) = user_id);
create policy "lists update own" on public.reading_lists for update
  using ((select auth.uid()) = user_id) with check ((select auth.uid()) = user_id);
create policy "lists delete own" on public.reading_lists for delete using ((select auth.uid()) = user_id);

create policy "list items visible" on public.reading_list_items for select using (
  exists (select 1 from public.reading_lists l
          where l.id = list_id and (l.is_public or l.user_id = (select auth.uid()))));
create policy "list items insert own" on public.reading_list_items for insert to authenticated with check (
  exists (select 1 from public.reading_lists l where l.id = list_id and l.user_id = (select auth.uid())));
create policy "list items delete own" on public.reading_list_items for delete using (
  exists (select 1 from public.reading_lists l where l.id = list_id and l.user_id = (select auth.uid())));

-- Reading + search history: private, owner only
create policy "history own" on public.reading_history for all to authenticated
  using ((select auth.uid()) = user_id) with check ((select auth.uid()) = user_id);
create policy "searches own" on public.search_history for all to authenticated
  using ((select auth.uid()) = user_id) with check ((select auth.uid()) = user_id);

-- ---------- Grants ----------
grant usage on schema public to anon, authenticated;
grant select on public.profiles, public.books, public.book_stats, public.reviews,
                public.reading_lists, public.reading_list_items to anon, authenticated;
grant insert, update, delete on public.books, public.reviews, public.reading_lists,
                public.reading_list_items to authenticated;
grant select, insert, update, delete on public.reading_history, public.search_history to authenticated;
grant update on public.profiles to authenticated;
revoke all on function public.recommend_books(int) from public;
grant execute on function public.recommend_books(int) to anon, authenticated;

-- ---------- Books ----------
-- No starter books: users add books from Open Library (Search, Home and Browse pages).
