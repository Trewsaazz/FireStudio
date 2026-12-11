-- run: select * from day_name(3)
create procedure day_name (n integer) returns (r varchar(10))
as
begin
  r = case n when 1 then 'Mon' when 2 then 'Tue' when 3 then 'Wed' else '?' end;
  suspend;
end
