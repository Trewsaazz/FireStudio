-- run: execute procedure restock
create procedure restock
as
begin
  for select id, qty from items where qty = 0 as cursor c do
    update items set qty = 50 where current of c;
end
