-- run: select * from sign_of(-4)
create procedure sign_of (n integer) returns (r varchar(10))
as
begin
  if (n < 0) then
    r = 'negative';
  else if (n = 0) then
    r = 'zero';
  else
    r = 'positive';
  suspend;
end
