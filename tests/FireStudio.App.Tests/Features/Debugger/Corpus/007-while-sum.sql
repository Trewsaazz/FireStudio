-- run: select * from sum_to(10)
create procedure sum_to (n integer) returns (total integer)
as
declare variable i integer = 1;
begin
  total = 0;
  while (i <= n) do
  begin
    total = total + i;
    i = i + 1;
  end
  suspend;
end
