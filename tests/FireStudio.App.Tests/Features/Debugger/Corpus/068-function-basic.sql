-- run: select add_two(40) from rdb$database
create function add_two (n integer) returns integer
as
begin
  return n + 2;
end
