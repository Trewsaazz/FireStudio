-- run: select * from count_items
create procedure count_items returns (n integer, cheapest numeric(9,2))
as
begin
  select count(*), min(price) from items where qty > (select min(qty) from items) into :n, :cheapest;
  suspend;
end
