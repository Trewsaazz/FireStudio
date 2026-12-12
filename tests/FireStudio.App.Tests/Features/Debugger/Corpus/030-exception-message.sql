-- run: select * from check_message(-1)
create procedure check_message (n integer) returns (ok integer)
as
begin
  if (n < 0) then
    exception e_negative 'custom message ' || n;
  ok = 1;
  suspend;
end
