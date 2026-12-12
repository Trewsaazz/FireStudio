-- run: select * from squares(5)
create procedure squares (n integer) returns (i integer, sq integer)
as
begin
  i = 1;
  while (i <= n) do
  begin
    sq = i * i;
    suspend;
    i = i + 1;
  end
end
