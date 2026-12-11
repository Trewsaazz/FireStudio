-- run: execute procedure upsert_item(1, 'Widget2')
create procedure upsert_item (item_id integer, item_name varchar(30))
as
begin
  update or insert into items (id, name) values (:item_id, :item_name) matching (id);
end
