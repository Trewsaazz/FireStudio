-- run: select is_even(4) from rdb$database
create function is_even (n integer) returns boolean deterministic
as
begin
  return mod(n, 2) = 0;
end
