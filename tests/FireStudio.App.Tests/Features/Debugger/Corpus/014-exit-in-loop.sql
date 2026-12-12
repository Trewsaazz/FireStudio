-- run: select * from exit_in_loop(5)
create procedure exit_in_loop (n integer) returns (i integer)
as
begin
  i = 0;
  while (i < 100) do
  begin
    i = i + 1;
    suspend;
    if (i >= n) then exit;
  end
end
