-- run: select * from raise_price(1, 10)
create procedure raise_price (item_id integer, percent integer) returns (old_price numeric(9,2), new_price numeric(9,2))
as
begin
  update items set price = price * (1 + :percent / 100.0) where id = :item_id
    returning old.price, new.price into :old_price, :new_price;
  suspend;
end
