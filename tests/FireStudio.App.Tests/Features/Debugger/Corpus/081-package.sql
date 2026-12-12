-- run: select pkg_math.triple(4) from rdb$database
create package pkg_math
as
begin
  function triple (n integer) returns integer;
  procedure squares (n integer) returns (i integer, sq integer);
end
--#
create package body pkg_math
as
begin
  function helper (n integer) returns integer
  as
  begin
    return n * 3;
  end

  function triple (n integer) returns integer
  as
  begin
    return helper(n);
  end

  procedure squares (n integer) returns (i integer, sq integer)
  as
  begin
    i = 1;
    while (i <= n) do
    begin
      sq = i * i;
      suspend;
      i = i + 1;
    end
  end
end
