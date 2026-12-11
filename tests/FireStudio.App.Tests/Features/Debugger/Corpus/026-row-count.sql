-- run: select * from touch_all
create procedure touch_all returns (n integer)
as
begin
  update items set qty = qty + 1;
  n = row_count;
  suspend;
end
