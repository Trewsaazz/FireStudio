-- run: select * from dynamic_rows('A')
create procedure dynamic_rows (cat varchar(10)) returns (id integer, name varchar(30))
as
begin
  for execute statement ('select id, name from items where category = :c order by id') (c := :cat) into :id, :name do
    suspend;
end
