-- run: select * from cursor_fields
create procedure cursor_fields returns (label varchar(50))
as
begin
  for select id, name from items order by id as cursor c do
    label = c.id || ':' || c.name;
  suspend;
end
