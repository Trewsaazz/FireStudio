-- run: select add_two_twice(1) from rdb$database
create function add_two_twice (n integer) returns integer
as
begin
  return add_two(add_two(n));
end
