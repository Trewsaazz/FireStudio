-- run: select * from first_square_over(50)
create procedure first_square_over (limit_value integer) returns (n integer)
as
begin
  n = 0;
  while (true) do
  begin
    n = n + 1;
    if (n * n > limit_value) then
      leave;
  end
  suspend;
end
