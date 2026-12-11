-- run: select * from stock_value
create procedure stock_value returns (total numeric(18,2))
as
declare variable p numeric(9,2);
declare variable q integer;
begin
  total = 0;
  for select price, qty from items into :p, :q do
  begin
    if (q > 0) then
      total = total + p * q;
  end
  suspend;
end
