-- run: delete from items where id = 5
create trigger items_biud for items active before insert or update or delete position 10
as
begin
  if (inserting) then
    insert into audit values (new.id, 'INS', null, new.name);
  else if (updating) then
    insert into audit values (new.id, 'UPD', old.name, new.name);
  else if (deleting) then
    insert into audit values (old.id, 'DEL', old.name, null);
end
