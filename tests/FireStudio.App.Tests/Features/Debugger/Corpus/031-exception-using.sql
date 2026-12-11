-- run: select * from check_using(-1)
create procedure check_using (n integer) returns (ok integer)
as
begin
  if (n < 0) then
    exception e_fmt using (n, 'check_using');
  ok = 1;
  suspend;
end
