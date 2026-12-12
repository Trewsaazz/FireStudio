-- run: update items set price = 12 where id = 1
create trigger items_bu for items active before update position 0
as
begin
  if (new.price <> old.price) then
    insert into audit (id, action, old_value, new_value) values (old.id, 'PRICE', old.price, new.price);
end
