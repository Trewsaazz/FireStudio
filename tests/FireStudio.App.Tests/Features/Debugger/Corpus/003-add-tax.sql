-- run: select * from add_tax(100)
create procedure add_tax (amount numeric(18,2)) returns (total numeric(18,2))
as
declare variable rate numeric(5,4);
begin
  select cast(price / 100 as numeric(5,4)) from items where id = 1 into :rate;
  total = amount * (1 + rate);
  suspend;
end
