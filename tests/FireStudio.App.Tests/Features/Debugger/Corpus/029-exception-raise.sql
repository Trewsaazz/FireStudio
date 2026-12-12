-- run: select * from check_positive(-1)
create procedure check_positive (n integer) returns (ok integer)
as
begin
  if (n < 0) then
    exception e_negative;
  ok = 1;
  suspend;
end
