-- run: select * from item_info(2)
create procedure item_info (item_id integer) returns (name varchar(30), price numeric(9,2))
as
begin
  select name, price from items where id = :item_id into :name, :price;
  suspend;
end
