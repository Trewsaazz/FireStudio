-- run: select * from factorial(6)
create procedure factorial (n integer) returns (r bigint)
as
declare variable sub bigint;
begin
  if (n <= 1) then
    r = 1;
  else
  begin
    execute procedure factorial(:n - 1) returning_values :sub;
    r = n * sub;
  end
  suspend;
end
