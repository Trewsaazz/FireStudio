-- run: select * from null_demo(null)
create procedure null_demo (p integer) returns (a integer, b varchar(10), c boolean)
as
begin
  a = coalesce(p, -1);
  b = iif(p is null, 'null', 'value');
  c = p is null;
  suspend;
end
