-- run: select * from odd_sum(10)
create procedure odd_sum (n integer) returns (total integer)
as
declare variable i integer = 0;
begin
  total = 0;
  while (i < n) do
  begin
    i = i + 1;
    if (mod(i, 2) = 0) then
      continue;
    total = total + i;
  end
  suspend;
end
