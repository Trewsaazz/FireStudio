-- run: select * from add_item(10, 'Sprocket')
create procedure add_item (item_id integer, item_name varchar(30)) returns (new_id integer)
as
begin
  insert into items (id, name, price) values (:item_id, :item_name, 1.5) returning id into :new_id;
  suspend;
end
