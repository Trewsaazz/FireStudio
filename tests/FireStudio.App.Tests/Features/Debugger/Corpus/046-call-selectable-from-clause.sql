-- run: select * from call_selectable(4)
create procedure call_selectable (n integer) returns (total integer)
as
begin
  select sum(i) from helper_rows(:n) into :total;
  suspend;
end
