-- run: select * from items_in_category('A')
create procedure items_in_category (cat varchar(10)) returns (id integer, name varchar(30))
as
begin
  for select id, name from items where category = :cat order by id into :id, :name do
    suspend;
end
