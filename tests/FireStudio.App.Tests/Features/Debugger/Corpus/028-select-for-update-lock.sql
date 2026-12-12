-- run: execute procedure lock_item(2)
create procedure lock_item (item_id integer)
as
declare variable n varchar(30);
begin
  select name from items where id = :item_id for update with lock into :n;
  update items set name = :n || '!' where id = :item_id;
end
