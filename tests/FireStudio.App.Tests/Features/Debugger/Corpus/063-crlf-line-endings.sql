-- run: select * from crlf_demo(4)
create procedure crlf_demo (n integer) returns (r integer)
as
declare variable i integer = 0;
begin
  r = 0;
  while (i < n) do
  begin
    i = i + 1;
    r = r + i;
  end
  suspend;
end
