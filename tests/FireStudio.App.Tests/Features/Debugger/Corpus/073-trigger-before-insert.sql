-- run: insert into items (id, name) values (20, 'Trig')
create trigger items_bi for items active before insert position 0
as
begin
  if (new.price is null) then new.price = 1;
  new.name = upper(new.name);
end
