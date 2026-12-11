-- run: execute procedure merge_stock(1, 5)
create procedure merge_stock (item_id integer, extra integer)
as
begin
  merge into items i
    using (select :item_id as id, :extra as extra from rdb$database) s
    on i.id = s.id
    when matched then update set qty = i.qty + s.extra
    when not matched then insert (id, name, qty) values (s.id, 'New', s.extra);
end
